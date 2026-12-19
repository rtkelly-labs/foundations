#:property PublishAot=false
// Checks a repository's Markdown against the docs standard (docs/repo-docs.md).
//
// Usage:
//   dotnet run <path>/docs-check.cs -- [<repo root>] [--strict] [--github] [--config <path>]
//
// Reads the files git tracks (*.md, *.mdx), so ignored and generated files are never checked. Errors fail the run;
// warnings fail it only with --strict. --github also prints workflow annotations. The optional config, by default
// `.docs-check.json` at the root, can ignore paths, change budgets and forbid text:
//
//   {
//     "ignore": ["specs/**", "CHANGELOG.md"],
//     "budgets": { "README.md": 1200, "docs/**": 2500 },
//     "forbid": [{ "pattern": "example-org/private-repo", "message": "never link the private notes repo" }]
//   }
//
// Rules:
//   DC001 error    a relative link leaves the repository
//   DC002 error    a relative link points at a file that does not exist
//   DC003 warning  a heading that holds a plan: next steps, TODO, roadmap, phases, open questions, progress
//   DC004 warning  a file over its word budget
//   DC005 warning  a file whose name or folder says it is a plan or roadmap
//   DC006 error    text the config forbids
//   DC007 warning  README.md or AGENTS.md is missing
//   DC008 error    the config cannot be read
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

#pragma warning disable CA1303 // CI log lines, not localizable UI text

var strict = false;
var github = false;
string? root = null;
string? configPath = null;
for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--strict": strict = true; break;
        case "--github": github = true; break;
        case "--config" when i + 1 < args.Length: configPath = args[++i]; break;
        case "-h" or "--help":
            Console.WriteLine("usage: docs-check.cs [<repo root>] [--strict] [--github] [--config <path>]");
            return 0;
        default:
            if (args[i].StartsWith('-', StringComparison.Ordinal) || root is not null)
            {
                Console.Error.WriteLine($"docs-check: unexpected argument '{args[i]}'");
                return 2;
            }

            root = args[i];
            break;
    }
}

root = Path.GetFullPath(root ?? ".");
var findings = new List<Finding>();
var config = Config.Load(Path.GetFullPath(configPath ?? Path.Join(root, ".docs-check.json")), findings);
var files = Tracked(root).Where(f => !config.Ignored(f)).ToList();

foreach (var required in new[] { "README.md", "AGENTS.md" })
{
    if (!File.Exists(Path.Join(root, required)))
    {
        findings.Add(new(required, 0, "DC007", Severity.Warning, $"{required} is missing"));
    }
}

foreach (var file in files)
{
    var full = Path.Join(root, file);
    if (!File.Exists(full))
    {
        continue;
    }

    var text = File.ReadAllText(full);
    var prose = Markdown.StripCode(text);
    var lines = prose.Split('\n');

    if (Rules.PlanFile().IsMatch(file))
    {
        findings.Add(new(file, 0, "DC005", Severity.Warning, "a plan or roadmap: keep plans outside the repository and the end state in docs"));
    }

    var budget = config.BudgetFor(file);
    var words = Rules.Word().Count(prose);
    if (budget is int limit && words > limit)
    {
        findings.Add(new(file, 0, "DC004", Severity.Warning, $"{words} words, over its budget of {limit}"));
    }

    for (var n = 0; n < lines.Length; n++)
    {
        var heading = Rules.PlanHeading().Match(lines[n]);
        if (heading.Success)
        {
            findings.Add(new(file, n + 1, "DC003", Severity.Warning, $"heading '{heading.Groups[1].Value.Trim()}' holds a plan: say what is true now"));
        }

        foreach (Match link in Rules.Link().Matches(lines[n]))
        {
            CheckLink(file, n + 1, link.Groups[1].Value);
        }

        if (Rules.ReferenceDefinition().Match(lines[n]) is { Success: true } definition)
        {
            CheckLink(file, n + 1, definition.Groups[1].Value);
        }
    }

    foreach (var forbid in config.Forbid)
    {
        var raw = text.Split('\n');
        for (var n = 0; n < raw.Length; n++)
        {
            if (forbid.Regex.IsMatch(raw[n]))
            {
                findings.Add(new(file, n + 1, "DC006", Severity.Error, forbid.Message));
            }
        }
    }
}

void CheckLink(string file, int line, string target)
{
    target = target.Trim('<', '>');
    if (target.Length == 0 || target.StartsWith('#', StringComparison.Ordinal) || Rules.Scheme().IsMatch(target) || target.StartsWith("//", StringComparison.Ordinal))
    {
        return;
    }

    var path = Uri.UnescapeDataString(target.Split('#', '?')[0]);
    if (path.Length == 0 || path.StartsWith('/', StringComparison.Ordinal) || path.Contains('{', StringComparison.Ordinal) || path.Contains('$', StringComparison.Ordinal))
    {
        return; // site routes and templated links
    }

    if (path.StartsWith('~', StringComparison.Ordinal))
    {
        findings.Add(new(file, line, "DC001", Severity.Error, $"link leaves the repository: {target}; link another repository by its https URL"));
        return;
    }

    var resolved = Path.GetFullPath(Path.Join(root, Path.GetDirectoryName(file) ?? string.Empty, path));
    if (resolved != root && !resolved.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
    {
        findings.Add(new(file, line, "DC001", Severity.Error, $"link leaves the repository: {target}; link another repository by its https URL"));
    }
    else if (!File.Exists(resolved) && !Directory.Exists(resolved) && !config.Ignored(Path.GetRelativePath(root, resolved).Replace('\\', '/')))
    {
        findings.Add(new(file, line, "DC002", Severity.Error, $"broken link: {target}"));
    }
}

// Annotation paths resolve against the workspace, which differs from the checked root when a caller passes a subfolder.
var workspace = Environment.GetEnvironmentVariable("GITHUB_WORKSPACE") is { Length: > 0 } ws ? Path.GetFullPath(ws) : Directory.GetCurrentDirectory();
foreach (var f in findings.OrderBy(f => f.Path, StringComparer.Ordinal).ThenBy(f => f.Line))
{
    var at = f.Line > 0 ? $"{f.Path}:{f.Line}" : f.Path;
    var kind = f.Severity == Severity.Error ? "error" : "warning";
    Console.WriteLine($"{at}: {f.Rule} {kind}: {f.Message}");
    if (github)
    {
        var annotated = Path.GetRelativePath(workspace, Path.Join(root, f.Path)).Replace('\\', '/');
        Console.WriteLine($"::{kind} file={annotated},line={Math.Max(f.Line, 1)},title={f.Rule}::{f.Message}");
    }
}

var errors = findings.Count(f => f.Severity == Severity.Error);
var warnings = findings.Count - errors;
Console.WriteLine($"docs-check: {files.Count} files, {errors} errors, {warnings} warnings");
return errors > 0 || (strict && warnings > 0) ? 1 : 0;

static IEnumerable<string> Tracked(string root)
{
    var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
    foreach (var a in new[] { "ls-files", "-z", "--", "*.md", "*.mdx" })
    {
        psi.ArgumentList.Add(a);
    }

    using var git = Process.Start(psi) ?? throw new InvalidOperationException("git did not start");
    var output = git.StandardOutput.ReadToEnd();
    git.WaitForExit();
    if (git.ExitCode != 0)
    {
        throw new InvalidOperationException($"git ls-files failed in {root}: {git.StandardError.ReadToEnd().Trim()}");
    }

    return output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
}

internal enum Severity
{
    Warning,
    Error,
}

internal sealed record Finding(string Path, int Line, string Rule, Severity Severity, string Message);

internal sealed record Forbidden(Regex Regex, string Message);

internal sealed class Config
{
    // The first matching glob wins, so specific paths come before general ones.
    private static readonly (string Glob, int Words)[] DefaultBudgets =
    [
        ("README.md", 800),
        ("AGENTS.md", 800),
        ("CLAUDE.md", 800),
        ("CONTEXT.md", 1000),
        ("docs/target-architecture.md", 1500),
        ("docs/adr/**", 1000),
        ("docs/**", 2000),
    ];

    private static readonly string[] DefaultIgnore = ["CHANGELOG.md", "**/CHANGELOG.md", "LICENSE.md", ".github/**"];

    private readonly List<(Regex Glob, int Words)> budgets = [];
    private readonly List<Regex> ignore = [];

    public List<Forbidden> Forbid { get; } = [];

    public static Config Load(string path, List<Finding> findings)
    {
        var config = new Config();
        var budgets = new List<(string, int)>();
        var ignore = new List<string>(DefaultIgnore);
        if (File.Exists(path))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var json = doc.RootElement;
                if (json.TryGetProperty("ignore", out var ig))
                {
                    ignore.AddRange(ig.EnumerateArray().Select(e => e.GetString()!));
                }

                if (json.TryGetProperty("budgets", out var b))
                {
                    budgets.AddRange(b.EnumerateObject().Select(p => (p.Name, p.Value.GetInt32())));
                }

                if (json.TryGetProperty("forbid", out var fb))
                {
                    foreach (var e in fb.EnumerateArray())
                    {
                        var pattern = e.GetProperty("pattern").GetString()!;
                        var message = e.TryGetProperty("message", out var m) ? m.GetString()! : $"forbidden text: {pattern}";
                        config.Forbid.Add(new(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)), message));
                    }
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or ArgumentException or FormatException)
            {
                findings.Add(new(Path.GetFileName(path), 0, "DC008", Severity.Error, $"config cannot be read: {e.Message}"));
            }
        }

        // The repo's budgets come first so they override the defaults for the same paths.
        foreach (var (glob, words) in budgets.Concat(DefaultBudgets))
        {
            config.budgets.Add((Glob(glob), words));
        }

        config.ignore.AddRange(ignore.Select(Glob));
        return config;
    }

    public bool Ignored(string file) => ignore.Any(g => g.IsMatch(file));

    public int? BudgetFor(string file)
    {
        foreach (var (glob, words) in budgets)
        {
            if (glob.IsMatch(file))
            {
                return words <= 0 ? null : words;
            }
        }

        return null;
    }

    /// <summary>A glob as a regex: <c>**</c> crosses folders, <c>*</c> and <c>?</c> do not.</summary>
    public static Regex Glob(string glob)
    {
        var pattern = Regex.Escape(glob.Replace('\\', '/'))
            .Replace(@"\*\*/", "(.*/)?", StringComparison.Ordinal)
            .Replace(@"\*\*", ".*", StringComparison.Ordinal)
            .Replace(@"\*", "[^/]*", StringComparison.Ordinal)
            .Replace(@"\?", "[^/]", StringComparison.Ordinal);
        return new Regex($"^{pattern}$", RegexOptions.CultureInvariant);
    }
}

internal static partial class Markdown
{
    /// <summary>The text with fenced code blocks and inline code blanked, keeping line numbers.</summary>
    public static string StripCode(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        string? fence = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (fence is null && Fence().Match(trimmed) is { Success: true } open)
            {
                fence = open.Value; // a closing fence uses the same character and is at least as long
                lines[i] = string.Empty;
            }
            else if (fence is not null)
            {
                if (Fence().Match(trimmed) is { Success: true } close && close.Value[0] == fence[0] && close.Value.Length >= fence.Length && trimmed[close.Length..].Trim().Length == 0)
                {
                    fence = null;
                }

                lines[i] = string.Empty;
            }
            else
            {
                lines[i] = InlineCode().Replace(lines[i], string.Empty);
            }
        }

        return string.Join('\n', lines);
    }

    [GeneratedRegex("`+[^`]*`+")]
    private static partial Regex InlineCode();

    [GeneratedRegex("^(`{3,}|~{3,})")]
    private static partial Regex Fence();
}

internal static partial class Rules
{
    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+((?:next steps?|to-?do|future work|roadmap|phase \d+|milestones?|open questions|backlog|implementation plan)\b.*|(?:plan|progress)\s*:?\s*)$", RegexOptions.IgnoreCase)]
    public static partial Regex PlanHeading();

    [GeneratedRegex(@"(^|/)((plan|roadmap|todo|backlog|gaps)\.mdx?$|[^/]*-roadmap\.mdx?$|plans/)", RegexOptions.IgnoreCase)]
    public static partial Regex PlanFile();

    // A destination may hold balanced parentheses, as in docs/guide(v2).md.
    [GeneratedRegex(@"\]\(\s*(<[^>]*>|(?:[^()\s]|\((?<depth>)|\)(?<-depth>))+(?(depth)(?!)))")]
    public static partial Regex Link();

    // A reference definition, `[label]: destination`, holds the destination of every `[text][label]` that uses it.
    [GeneratedRegex(@"^\s{0,3}\[[^\]]+\]:\s*(<[^>]*>|\S+)")]
    public static partial Regex ReferenceDefinition();

    [GeneratedRegex(@"^[a-z][a-z0-9+.-]*:", RegexOptions.IgnoreCase)]
    public static partial Regex Scheme();

    [GeneratedRegex(@"\S+")]
    public static partial Regex Word();
}
