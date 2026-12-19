#:property PublishAot=false
// Deterministic shallow sparse git restore for pinned external repositories and subfolders.
//
// Usage:
//   dotnet run <path>/git-restore.cs -- --manifest git-pins.json
//   dotnet run <path>/git-restore.cs -- --repo <url> --sha <40-hex> --path <dir> [--path <dir2>...] --dest <dir>
//
// Guarantees:
//   - Requires a full 40-character commit SHA (rejects mutable branches/tags/short SHAs).
//   - Uses --depth 1 --filter=blob:none with --cone sparse-checkout so only requested paths
//     (and ancestor metadata such as .gitattributes) are transferred.
//   - Pins core.autocrlf=false and core.eol=lf locally so .gitattributes rules (including
//     intentional CRLF fixtures) are respected identically on Windows, macOS and Linux.
//   - Fast-paths warm restores when HEAD, sparse paths and working tree already match.
//   - Optionally authenticates github.com requests via GITHUB_TOKEN without writing secrets to disk.
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

var manifestPath = (string?)null;
string? cliRepo = null;
string? cliSha = null;
string? cliDest = null;
var cliPaths = new List<string>();

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--manifest": manifestPath = NextArg(args, ref i, "--manifest"); break;
        case "--repo": cliRepo = NextArg(args, ref i, "--repo"); break;
        case "--sha": cliSha = NextArg(args, ref i, "--sha"); break;
        case "--path": cliPaths.Add(NextArg(args, ref i, "--path")); break;
        case "--dest": cliDest = NextArg(args, ref i, "--dest"); break;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]}");
            return 2;
    }
}

List<GitPin> pins;
if (manifestPath is not null)
{
    if (!File.Exists(manifestPath))
    {
        Console.Error.WriteLine($"Manifest not found: {manifestPath}");
        return 2;
    }

    var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
    var manifest = JsonSerializer.Deserialize<GitPinManifest>(File.ReadAllText(manifestPath), options);
    pins = manifest?.Pins ?? [];
}
else if (cliRepo is not null && cliSha is not null && cliDest is not null)
{
    pins = [new GitPin(cliRepo, cliSha, cliPaths, cliDest)];
}
else
{
    Console.Error.WriteLine("usage: git-restore.cs --manifest <file> | --repo <url> --sha <40-hex> [--path <dir>]... --dest <dir>");
    return 2;
}

if (pins.Count == 0)
{
    Console.Error.WriteLine("No pins to restore.");
    return 2;
}

var shaPattern = new Regex("^[0-9a-f]{40}$", RegexOptions.Compiled);
var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN");

foreach (var pin in pins)
{
    var sha = pin.Sha.ToLowerInvariant();
    if (!shaPattern.IsMatch(sha))
    {
        Console.Error.WriteLine($"Pin '{pin.Dest}' must use a full 40-character lowercase hex commit SHA (got '{pin.Sha}').");
        return 1;
    }

    var dest = Path.GetFullPath(pin.Dest);
    var normalizedPaths = (pin.Paths ?? [])
        .Select(p => p.Replace('\\', '/').Trim('/'))
        .Where(p => p.Length > 0)
        .Distinct(StringComparer.Ordinal)
        .OrderBy(p => p, StringComparer.Ordinal)
        .ToArray();

    if (IsUpToDate(dest, pin.Repo, sha, normalizedPaths))
    {
        Console.WriteLine($"Up to date: {pin.Dest} @ {sha[..12]}");
        continue;
    }

    RestorePin(dest, pin.Repo, sha, normalizedPaths, token);
    Console.WriteLine($"Restored:   {pin.Dest} @ {sha[..12]}");
}

return 0;

static string NextArg(string[] args, ref int index, string flag)
{
    if (index + 1 >= args.Length)
    {
        throw new ArgumentException($"Missing value for {flag}");
    }

    return args[++index];
}

static bool IsUpToDate(string dest, string repo, string sha, string[] paths)
{
    if (!Directory.Exists(Path.Combine(dest, ".git")))
    {
        return false;
    }

    var (headCode, headOut, _) = RunGit(dest, ["rev-parse", "--verify", "HEAD"], allowFailure: true);
    if (headCode != 0 || !string.Equals(headOut.Trim(), sha, StringComparison.OrdinalIgnoreCase))
    {
        return false;
    }

    var (urlCode, urlOut, _) = RunGit(dest, ["remote", "get-url", "origin"], allowFailure: true);
    if (urlCode != 0 || !string.Equals(urlOut.Trim(), repo, StringComparison.Ordinal))
    {
        return false;
    }

    if (paths.Length > 0)
    {
        var (spCode, spOut, _) = RunGit(dest, ["sparse-checkout", "list"], allowFailure: true);
        if (spCode != 0)
        {
            return false;
        }

        var current = spOut
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim('/'))
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToArray();
        if (!current.SequenceEqual(paths, StringComparer.Ordinal))
        {
            return false;
        }
    }

    var (statusCode, statusOut, _) = RunGit(dest, ["status", "--porcelain"], allowFailure: true);
    return statusCode == 0 && string.IsNullOrWhiteSpace(statusOut);
}

static void RestorePin(string dest, string repo, string sha, string[] paths, string? token)
{
    Directory.CreateDirectory(dest);

    if (!Directory.Exists(Path.Combine(dest, ".git")))
    {
        RunGit(dest, ["init", "-q"]);
    }

    RunGit(dest, ["config", "core.autocrlf", "false"]);
    RunGit(dest, ["config", "core.eol", "lf"]);
    RunGit(dest, ["config", "advice.detachedHead", "false"]);

    var (urlCode, _, _) = RunGit(dest, ["remote", "get-url", "origin"], allowFailure: true);
    if (urlCode == 0)
    {
        RunGit(dest, ["remote", "set-url", "origin", repo]);
    }
    else
    {
        RunGit(dest, ["remote", "add", "origin", repo]);
    }

    if (paths.Length > 0)
    {
        RunGit(dest, ["sparse-checkout", "init", "--cone"]);
        RunGit(dest, ["sparse-checkout", "set", "--", .. paths]);
    }
    else
    {
        RunGit(dest, ["sparse-checkout", "disable"], allowFailure: true);
    }

    var authArgs = BuildAuthArgs(repo, token);
    RunGit(dest, [.. authArgs, "fetch", "-q", "--depth", "1", "--filter=blob:none", "origin", sha]);
    RunGit(dest, [.. authArgs, "checkout", "-q", "--force", "FETCH_HEAD"]);

    var (_, verified, _) = RunGit(dest, ["rev-parse", "--verify", "HEAD"]);
    if (!string.Equals(verified.Trim(), sha, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Checked out commit '{verified.Trim()}' does not match expected '{sha}'.");
    }
}

static string[] BuildAuthArgs(string repo, string? token)
{
    if (string.IsNullOrWhiteSpace(token) || !repo.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
    {
        return [];
    }

    var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($"x-access-token:{token}"));
    return ["-c", $"http.https://github.com/.extraHeader=AUTHORIZATION: basic {basic}"];
}

static (int ExitCode, string StdOut, string StdErr) RunGit(string workingDirectory, string[] arguments, bool allowFailure = false)
{
    var psi = new ProcessStartInfo("git")
    {
        WorkingDirectory = workingDirectory,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };

    foreach (var arg in arguments)
    {
        psi.ArgumentList.Add(arg);
    }

    using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start git.");
    var stdout = process.StandardOutput.ReadToEnd();
    var stderr = process.StandardError.ReadToEnd();
    process.WaitForExit();

    if (process.ExitCode != 0 && !allowFailure)
    {
        throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed ({process.ExitCode}): {stderr.Trim()}");
    }

    return (process.ExitCode, stdout, stderr);
}

sealed record GitPinManifest(List<GitPin> Pins);
sealed record GitPin(string Repo, string Sha, List<string>? Paths, string Dest);
