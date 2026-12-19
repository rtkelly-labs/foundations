#:property PublishAot=false
// Deterministic shallow sparse git restore for pinned external repositories and subfolders.
//
// Usage:
//   dotnet run <path>/git-restore.cs -- --manifest git-pins.json
//   dotnet run <path>/git-restore.cs -- --repo <url> --sha <40-hex> [--path <dir>]... --dest <dir>
//
// Guarantees:
//   - Requires a full 40-character commit SHA (rejects mutable branches/tags/short SHAs).
//   - Uses --depth 1 --filter=blob:none with --cone sparse-checkout so only requested paths
//     (and ancestor metadata such as .gitattributes) are transferred.
//   - Pins core.autocrlf=false and core.eol=lf locally so .gitattributes rules (including
//     intentional CRLF fixtures) are respected identically on Windows, macOS and Linux.
//   - Fast-paths warm restores when HEAD, remote URL, sparse paths and working tree already match.
//   - Optionally authenticates github.com requests via GITHUB_TOKEN via GIT_CONFIG_* env vars
//     without writing secrets to disk or exposing them on command lines.

using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

string? manifestPath = null;
string? cliRepo = null;
string? cliSha = null;
string? cliDest = null;
var cliPaths = new List<string>();

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--manifest" when i + 1 < args.Length:
            manifestPath = args[++i];
            break;
        case "--repo" when i + 1 < args.Length:
            cliRepo = args[++i];
            break;
        case "--sha" when i + 1 < args.Length:
            cliSha = args[++i];
            break;
        case "--path" when i + 1 < args.Length:
            cliPaths.Add(args[++i]);
            break;
        case "--dest" when i + 1 < args.Length:
            cliDest = args[++i];
            break;
        default:
            Console.Error.WriteLine($"Unknown or incomplete argument: {args[i]}");
            return 2;
    }
}

string baseDir;
List<GitPin> pins;
if (manifestPath is not null)
{
    var fullManifestPath = Path.GetFullPath(manifestPath);
    if (!File.Exists(fullManifestPath))
    {
        Console.Error.WriteLine($"Manifest not found: {manifestPath}");
        return 2;
    }

    baseDir = Path.GetDirectoryName(fullManifestPath) ?? Directory.GetCurrentDirectory();
    try
    {
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var manifest = JsonSerializer.Deserialize<GitPinManifest>(File.ReadAllText(fullManifestPath), options);
        pins = manifest?.Pins ?? [];
    }
    catch (JsonException ex)
    {
        Console.Error.WriteLine($"Invalid manifest '{manifestPath}': {ex.Message}");
        return 2;
    }
}
else if (cliRepo is not null && cliSha is not null && cliDest is not null)
{
    baseDir = Directory.GetCurrentDirectory();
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
var seenDests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

foreach (var pin in pins)
{
    if (string.IsNullOrWhiteSpace(pin.Repo))
    {
        Console.Error.WriteLine($"Pin '{pin.Dest ?? "<unnamed>"}' is missing a repository URL ('repo').");
        return 1;
    }

    if (string.IsNullOrWhiteSpace(pin.Dest))
    {
        Console.Error.WriteLine($"Pin for '{pin.Repo}' is missing a destination path ('dest').");
        return 1;
    }

    var sha = (pin.Sha ?? string.Empty).Trim().ToLowerInvariant();
    if (!shaPattern.IsMatch(sha))
    {
        Console.Error.WriteLine($"Pin '{pin.Dest}' must use a full 40-character hex commit SHA (got '{pin.Sha ?? string.Empty}').");
        return 1;
    }

    var dest = Path.GetFullPath(pin.Dest, baseDir);
    if (!seenDests.Add(dest))
    {
        Console.Error.WriteLine($"Duplicate destination path in manifest: '{pin.Dest}'.");
        return 1;
    }

    var rawPaths = pin.Paths ?? [];
    var normalizedList = new List<string>();
    foreach (var rawPath in rawPaths)
    {
        var normalized = (rawPath ?? string.Empty).Replace('\\', '/').Trim('/');
        if (normalized.Length == 0)
        {
            continue;
        }

        if (normalized.Split('/').Any(static segment => segment is "." or ".."))
        {
            Console.Error.WriteLine($"Pin '{pin.Dest}' has invalid path '{rawPath}': '.' and '..' segments are not allowed.");
            return 1;
        }

        normalizedList.Add(normalized);
    }

    var normalizedPaths = normalizedList
        .Distinct(StringComparer.Ordinal)
        .OrderBy(static p => p, StringComparer.Ordinal)
        .ToArray();

    if (IsUpToDate(dest, pin.Repo.Trim(), sha, normalizedPaths))
    {
        Console.WriteLine($"Up to date: {pin.Dest} @ {sha[..12]}");
        continue;
    }

    RestorePin(dest, pin.Repo.Trim(), sha, normalizedPaths, token);
    Console.WriteLine($"Restored:   {pin.Dest} @ {sha[..12]}");
}

return 0;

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
            .Select(static p => p.Trim('/'))
            .OrderBy(static p => p, StringComparer.Ordinal)
            .ToArray();
        if (!current.SequenceEqual(paths, StringComparer.Ordinal))
        {
            return false;
        }
    }
    else
    {
        var (cfgCode, cfgOut, _) = RunGit(dest, ["config", "--bool", "core.sparseCheckout"], allowFailure: true);
        if (cfgCode == 0 && string.Equals(cfgOut.Trim(), "true", StringComparison.OrdinalIgnoreCase))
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

    var authEnv = BuildAuthEnv(repo, token);
    RunGit(dest, ["fetch", "-q", "--depth", "1", "--filter=blob:none", "origin", sha], extraEnv: authEnv);
    RunGit(dest, ["checkout", "-q", "--force", "FETCH_HEAD"], extraEnv: authEnv);

    var (_, verified, _) = RunGit(dest, ["rev-parse", "--verify", "HEAD"]);
    if (!string.Equals(verified.Trim(), sha, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Checked out commit '{verified.Trim()}' does not match expected '{sha}'.");
    }
}

static Dictionary<string, string>? BuildAuthEnv(string repo, string? token)
{
    if (string.IsNullOrWhiteSpace(token) || !repo.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase))
    {
        return null;
    }

    var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($"x-access-token:{token}"));
    return new Dictionary<string, string>
    {
        ["GIT_CONFIG_COUNT"] = "1",
        ["GIT_CONFIG_KEY_0"] = "http.https://github.com/.extraHeader",
        ["GIT_CONFIG_VALUE_0"] = $"AUTHORIZATION: basic {basic}",
    };
}

static (int ExitCode, string StdOut, string StdErr) RunGit(
    string workingDirectory,
    string[] arguments,
    bool allowFailure = false,
    Dictionary<string, string>? extraEnv = null)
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

    if (extraEnv is not null)
    {
        foreach (var (key, value) in extraEnv)
        {
            psi.Environment[key] = value;
        }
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

sealed record GitPinManifest(List<GitPin>? Pins);
sealed record GitPin(string? Repo, string? Sha, List<string>? Paths, string? Dest);
