#:property PublishAot=false
// Checks a repository's Markdown and source code comments against the docs standard (docs/repo-docs.md).
//
// Usage:
//   dotnet run <path>/docs-check.cs -- [<repo root>] [--strict] [--github] [--config <path>]
//
// Reads the files git tracks (*.md, *.mdx, *.cs, *.ts, *.tsx, *.js, *.jsx), so ignored and generated files are never
// checked. Errors fail the run; warnings fail it only with --strict. --github also prints workflow annotations. The
// optional config, by default `.docs-check.json` at the root, can ignore paths, change budgets, configure comment
// checks and forbid text:
//
//   {
//     "ignore": ["specs/**", "CHANGELOG.md"],
//     "budgets": { "README.md": 1200, "docs/**": 2500 },
//     "comments": { "include": ["src/**/*.cs", "src/**/*.{ts,tsx,js,jsx}"], "maxDocProseLines": 4, "maxInlineLines": 3, "requireHeadingAnchor": true },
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
//   DC009 error    a #heading anchor in a link does not exist in the target Markdown file
//   DC010 warning  a code comment links to a doc file without a #heading anchor to narrow context
//   DC011 warning  a code comment prose block exceeds its narrow-paragraph line budget (code/example blocks exempt)
//   DC012 error    a doc link in a code comment leaves the repository or points at a missing file
//   DC013 warning  comment boilerplate or divider noise (ASCII banners, TODO/TBD or default-template doc summaries)
//   DC014 warning  README.md is missing a single-paragraph opening hook (<= 200 words) under # Title
using System.Diagnostics;
using System.Text;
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
var files = Tracked(root, "*.md", "*.mdx").Where(f => !config.Ignored(f)).ToList();
var headingsCache = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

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

    if (string.Equals(file, "README.md", StringComparison.OrdinalIgnoreCase))
    {
        CheckReadmeHook(file, text, findings);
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

var codeFiles = Tracked(root, "*.cs", "*.ts", "*.tsx", "*.js", "*.jsx")
    .Where(f => !config.Ignored(f) && config.Comments.Matches(f))
    .ToList();

foreach (var file in codeFiles)
{
    var full = Path.Join(root, file);
    if (!File.Exists(full))
    {
        continue;
    }

    CodeComments.Check(file, File.ReadAllText(full), config.Comments, findings, CheckCodeDocLink);
}

HashSet<string> HeadingsFor(string fullPath)
{
    if (!headingsCache.TryGetValue(fullPath, out var set))
    {
        set = File.Exists(fullPath) ? Markdown.Headings(File.ReadAllText(fullPath)) : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        headingsCache[fullPath] = set;
    }

    return set;
}

void CheckHeading(string sourceFile, int line, string targetFullPath, string displayPath, string anchor)
{
    var slug = Uri.UnescapeDataString(anchor).Trim();
    if (slug.Length == 0)
    {
        return;
    }

    if (!HeadingsFor(targetFullPath).Contains(slug))
    {
        findings.Add(new(sourceFile, line, "DC009", Severity.Error, $"broken heading anchor '#{anchor}' in {displayPath}"));
    }
}

void CheckLink(string file, int line, string target)
{
    target = target.Trim('<', '>');
    if (target.Length == 0 || Rules.Scheme().IsMatch(target) || target.StartsWith("//", StringComparison.Ordinal))
    {
        return;
    }

    var hashIndex = target.IndexOf('#', StringComparison.Ordinal);
    var anchor = hashIndex >= 0 ? target[(hashIndex + 1)..] : null;
    var withoutFragment = hashIndex >= 0 ? target[..hashIndex] : target;
    var path = Uri.UnescapeDataString(withoutFragment.Split('?')[0]);

    if (path.Length == 0)
    {
        if (anchor is { Length: > 0 })
        {
            CheckHeading(file, line, Path.Join(root, file), file, anchor);
        }

        return;
    }

    if (path.StartsWith('/', StringComparison.Ordinal) || path.Contains('{', StringComparison.Ordinal) || path.Contains('$', StringComparison.Ordinal))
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
    else if (anchor is { Length: > 0 } && File.Exists(resolved) && (resolved.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || resolved.EndsWith(".mdx", StringComparison.OrdinalIgnoreCase)))
    {
        var display = Path.GetRelativePath(root, resolved).Replace('\\', '/');
        CheckHeading(file, line, resolved, display, anchor);
    }
}

void CheckCodeDocLink(string file, int line, string target)
{
    var hashIndex = target.IndexOf('#', StringComparison.Ordinal);
    var anchor = hashIndex >= 0 ? target[(hashIndex + 1)..].TrimEnd('.', ',', ';', ')', ']') : null;
    var path = hashIndex >= 0 ? target[..hashIndex] : target;

    var resolved = Path.GetFullPath(Path.Join(root, path));
    if (resolved != root && !resolved.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
    {
        findings.Add(new(file, line, "DC012", Severity.Error, $"doc link in comment leaves the repository: {target}"));
        return;
    }

    if (!File.Exists(resolved))
    {
        findings.Add(new(file, line, "DC012", Severity.Error, $"broken doc link in comment: {target}"));
        return;
    }

    if (string.IsNullOrEmpty(anchor))
    {
        if (config.Comments.RequireHeadingAnchor)
        {
            findings.Add(new(file, line, "DC010", Severity.Warning, $"doc link '{path}' has no #heading anchor; link to a specific heading to narrow context"));
        }

        return;
    }

    var display = Path.GetRelativePath(root, resolved).Replace('\\', '/');
    CheckHeading(file, line, resolved, display, anchor);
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

static IEnumerable<string> Tracked(string root, params string[] patterns)
{
    var psi = new ProcessStartInfo("git") { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = root };
    psi.ArgumentList.Add("ls-files");
    psi.ArgumentList.Add("-z");
    psi.ArgumentList.Add("--");
    foreach (var pattern in patterns)
    {
        psi.ArgumentList.Add(pattern);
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

static void CheckReadmeHook(string file, string markdown, List<Finding> findings)
{
    const int MaxHookWords = 200;
    var lines = markdown.ReplaceLineEndings("\n").Split('\n');
    var h1Line = -1;
    string? openFence = null;

    static string? FenceMarker(string trimmed)
    {
        if (trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            var n = 0;
            while (n < trimmed.Length && trimmed[n] == '`')
            {
                n++;
            }

            return new string('`', n);
        }

        if (trimmed.StartsWith("~~~", StringComparison.Ordinal))
        {
            var n = 0;
            while (n < trimmed.Length && trimmed[n] == '~')
            {
                n++;
            }

            return new string('~', n);
        }

        return null;
    }

    for (var i = 0; i < lines.Length; i++)
    {
        var trimmed = lines[i].Trim();
        if (openFence is not null)
        {
            if (trimmed.StartsWith(openFence, StringComparison.Ordinal) && trimmed.Trim(openFence[0]).Length == 0)
            {
                openFence = null;
            }

            continue;
        }

        if (FenceMarker(trimmed) is { } marker)
        {
            openFence = marker;
            continue;
        }

        if (Regex.IsMatch(lines[i], @"^#\s+\S"))
        {
            h1Line = i;
            break;
        }
    }

    if (h1Line < 0)
    {
        findings.Add(new(file, 1, "DC014", Severity.Warning, "README.md needs a `# Title` heading followed by a single-paragraph hook (at most 200 words)"));
        return;
    }

    var proseParagraphs = new List<(int Line, string Text)>();
    var current = new List<string>();
    var currentStart = 0;
    var hitNonProseBlock = false;
    openFence = null;

    void Flush()
    {
        if (current.Count > 0)
        {
            proseParagraphs.Add((currentStart, string.Join(' ', current)));
            current.Clear();
        }
    }

    for (var i = h1Line + 1; i < lines.Length; i++)
    {
        var trimmed = lines[i].Trim();
        if (openFence is not null)
        {
            if (trimmed.StartsWith(openFence, StringComparison.Ordinal) && trimmed.Trim(openFence[0]).Length == 0)
            {
                openFence = null;
            }

            continue;
        }

        if (FenceMarker(trimmed) is { } marker)
        {
            Flush();
            hitNonProseBlock = true;
            openFence = marker;
            continue;
        }

        if (Regex.IsMatch(trimmed, @"^##\s+"))
        {
            break;
        }

        if (trimmed.Length == 0)
        {
            Flush();
            continue;
        }

        // Skip leading badge/image/comment lines right under # Title.
        if (proseParagraphs.Count == 0 && current.Count == 0 && Regex.IsMatch(trimmed, @"^(?:\[!\[|!\[|<img\b|<p\b|<a\b|<!--)"))
        {
            continue;
        }

        // Fenced blocks, tables, lists, blockquotes, and thematic breaks end the opening hook area.
        if (trimmed.StartsWith('|', StringComparison.Ordinal)
            || trimmed.StartsWith("- ", StringComparison.Ordinal)
            || trimmed.StartsWith("* ", StringComparison.Ordinal)
            || trimmed.StartsWith('>', StringComparison.Ordinal)
            || Regex.IsMatch(trimmed, @"^(?:\d+\.\s+|(?:---+|\*\*\*+|___+)$)"))
        {
            Flush();
            hitNonProseBlock = true;
            continue;
        }

        if (hitNonProseBlock)
        {
            continue;
        }

        if (current.Count == 0)
        {
            currentStart = i + 1;
        }

        current.Add(trimmed);
    }

    Flush();

    if (proseParagraphs.Count == 0)
    {
        findings.Add(new(file, h1Line + 1, "DC014", Severity.Warning, "README.md needs a single-paragraph opening hook under `# Title` (at most 200 words)"));
        return;
    }

    if (proseParagraphs.Count > 1)
    {
        findings.Add(new(file, proseParagraphs[1].Line, "DC014", Severity.Warning, $"README.md opening hook spans {proseParagraphs.Count} paragraphs before the first section; keep the hook to a single paragraph (at most {MaxHookWords} words)"));
        return;
    }

    var (line, hookText) = proseParagraphs[0];
    var hookWords = Rules.Word().Count(hookText);
    if (hookWords > MaxHookWords)
    {
        findings.Add(new(file, line, "DC014", Severity.Warning, $"README.md opening hook is {hookWords} words, over the {MaxHookWords}-word limit"));
    }
}

internal enum Severity
{
    Warning,
    Error,
}

internal sealed record Finding(string Path, int Line, string Rule, Severity Severity, string Message);

internal sealed record Forbidden(Regex Regex, string Message);

internal sealed class CommentConfig
{
    private readonly List<Regex> include =
    [
        Config.Glob("src/**/*.cs"),
        Config.Glob("src/**/*.ts"),
        Config.Glob("src/**/*.tsx"),
        Config.Glob("src/**/*.js"),
        Config.Glob("src/**/*.jsx"),
    ];

    public int MaxDocProseLines { get; set; } = 4;

    public int MaxInlineLines { get; set; } = 3;

    public bool RequireHeadingAnchor { get; set; } = true;

    public void SetInclude(IEnumerable<string> globs)
    {
        include.Clear();
        include.AddRange(globs.Select(Config.Glob));
    }

    public bool Matches(string file) => include.Any(g => g.IsMatch(file));
}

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

    public CommentConfig Comments { get; } = new();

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

                if (json.TryGetProperty("comments", out var cm))
                {
                    if (cm.TryGetProperty("include", out var inc))
                    {
                        config.Comments.SetInclude(inc.EnumerateArray().Select(e => e.GetString()!));
                    }

                    if (cm.TryGetProperty("maxDocProseLines", out var docMax))
                    {
                        config.Comments.MaxDocProseLines = docMax.GetInt32();
                    }
                    else if (cm.TryGetProperty("maxXmlProseLines", out var xmlMax))
                    {
                        config.Comments.MaxDocProseLines = xmlMax.GetInt32();
                    }

                    if (cm.TryGetProperty("maxInlineLines", out var inlineMax))
                    {
                        config.Comments.MaxInlineLines = inlineMax.GetInt32();
                    }

                    if (cm.TryGetProperty("requireHeadingAnchor", out var reqAnchor))
                    {
                        config.Comments.RequireHeadingAnchor = reqAnchor.GetBoolean();
                    }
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

    /// <summary>A glob as a regex: <c>**</c> crosses folders, <c>*</c> and <c>?</c> do not, and <c>{a,b}</c> matches alternatives.</summary>
    public static Regex Glob(string glob) => new($"^{GlobPattern(glob.Replace('\\', '/'))}$", RegexOptions.CultureInvariant);

    private static string GlobPattern(string glob)
    {
        var sb = new StringBuilder(glob.Length * 2);
        for (var i = 0; i < glob.Length; i++)
        {
            if (glob[i] == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                if (i + 2 < glob.Length && glob[i + 2] == '/')
                {
                    _ = sb.Append("(.*/)?");
                    i += 2;
                }
                else
                {
                    _ = sb.Append(".*");
                    i++;
                }

                continue;
            }

            if (glob[i] == '*')
            {
                _ = sb.Append("[^/]*");
                continue;
            }

            if (glob[i] == '?')
            {
                _ = sb.Append("[^/]");
                continue;
            }

            if (glob[i] == '{')
            {
                var relClose = glob.AsSpan(i + 1).IndexOf('}');
                if (relClose > 0)
                {
                    var close = i + 1 + relClose;
                    var parts = glob[(i + 1)..close].Split(',');
                    _ = sb.Append("(?:").Append(string.Join('|', parts.Select(GlobPattern))).Append(')');
                    i = close;
                    continue;
                }
            }

            _ = sb.Append(Regex.Escape(glob[i].ToString()));
        }

        return sb.ToString();
    }
}

internal static partial class CodeComments
{
    public static void Check(string file, string text, CommentConfig config, List<Finding> findings, Action<string, int, string> checkDocLink)
    {
        var isCSharp = file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase);
        var masked = MaskStrings(text, isCSharp);
        ScanCommentDocLinks(file, masked, checkDocLink);
        if (isCSharp)
        {
            CheckCSharp(file, masked, config, findings);
            return;
        }

        CheckJsTs(file, masked, config, findings);
    }

    /// <summary>Validates every docs/ link inside any line comment (standalone or trailing) or block comment.</summary>
    private static void ScanCommentDocLinks(string file, string masked, Action<string, int, string> checkDocLink)
    {
        var line = 1;
        for (var i = 0; i < masked.Length; i++)
        {
            if (masked[i] == '\n')
            {
                line++;
                continue;
            }

            if (masked[i] == '/' && i + 1 < masked.Length && masked[i + 1] == '/')
            {
                var start = i + 2;
                var end = start;
                while (end < masked.Length && masked[end] != '\n')
                {
                    end++;
                }

                foreach (Match match in DocRef().Matches(masked[start..end]))
                {
                    checkDocLink(file, line, match.Groups[1].Value);
                }

                i = end - 1;
                continue;
            }

            if (masked[i] == '/' && i + 1 < masked.Length && masked[i + 1] == '*')
            {
                i += 2;
                var segStart = i;
                while (i < masked.Length)
                {
                    if (masked[i] == '\n')
                    {
                        foreach (Match match in DocRef().Matches(masked[segStart..i]))
                        {
                            checkDocLink(file, line, match.Groups[1].Value);
                        }

                        line++;
                        segStart = i + 1;
                        i++;
                        continue;
                    }

                    if (masked[i] == '*' && i + 1 < masked.Length && masked[i + 1] == '/')
                    {
                        foreach (Match match in DocRef().Matches(masked[segStart..i]))
                        {
                            checkDocLink(file, line, match.Groups[1].Value);
                        }

                        i++;
                        break;
                    }

                    i++;
                }
            }
        }
    }

    /// <summary>Replaces characters inside string and template literals with spaces while preserving line numbers and comments.</summary>
    private static string MaskStrings(string text, bool isCSharp)
    {
        var src = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        var sb = new StringBuilder(src.Length);
        var templateBraces = new Stack<int>();
        var inTemplate = false;

        for (var i = 0; i < src.Length; i++)
        {
            if (inTemplate)
            {
                var tc = src[i];
                if (tc == '\n')
                {
                    _ = sb.Append('\n');
                }
                else if (tc == '\\' && i + 1 < src.Length)
                {
                    _ = sb.Append(' ');
                    i++;
                    _ = sb.Append(src[i] == '\n' ? '\n' : ' ');
                }
                else if (tc == '$' && i + 1 < src.Length && src[i + 1] == '{')
                {
                    _ = sb.Append("${");
                    i++;
                    templateBraces.Push(0);
                    inTemplate = false;
                }
                else if (tc == '`')
                {
                    _ = sb.Append(' ');
                    inTemplate = false;
                }
                else
                {
                    _ = sb.Append(' ');
                }

                continue;
            }

            var c = src[i];

            if (templateBraces.Count > 0)
            {
                if (c == '{')
                {
                    templateBraces.Push(templateBraces.Pop() + 1);
                    _ = sb.Append(c);
                    continue;
                }

                if (c == '}')
                {
                    var depth = templateBraces.Pop();
                    _ = sb.Append(c);
                    if (depth == 0)
                    {
                        inTemplate = true;
                    }
                    else
                    {
                        templateBraces.Push(depth - 1);
                    }

                    continue;
                }
            }

            // Line comment: preserve verbatim to end of line.
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
            {
                while (i < src.Length && src[i] != '\n')
                {
                    _ = sb.Append(src[i++]);
                }

                if (i < src.Length)
                {
                    _ = sb.Append('\n');
                }

                continue;
            }

            // Block comment (including JSDoc): preserve verbatim to closing */.
            if (c == '/' && i + 1 < src.Length && src[i + 1] == '*')
            {
                _ = sb.Append("/*");
                i += 2;
                while (i < src.Length)
                {
                    if (src[i] == '*' && i + 1 < src.Length && src[i + 1] == '/')
                    {
                        _ = sb.Append("*/");
                        i++;
                        break;
                    }

                    _ = sb.Append(src[i++]);
                }

                continue;
            }

            if (isCSharp)
            {
                // C# raw string literal: optional $... followed by 3+ quotes.
                var rawPos = i;
                while (rawPos < src.Length && src[rawPos] == '$')
                {
                    rawPos++;
                }

                var quoteStart = rawPos;
                while (rawPos < src.Length && src[rawPos] == '"')
                {
                    rawPos++;
                }

                var quoteCount = rawPos - quoteStart;
                if (quoteCount >= 3)
                {
                    for (var k = i; k < rawPos; k++)
                    {
                        _ = sb.Append(' ');
                    }

                    i = rawPos;
                    while (i < src.Length)
                    {
                        if (src[i] == '"')
                        {
                            var run = 0;
                            while (i + run < src.Length && src[i + run] == '"')
                            {
                                run++;
                            }

                            for (var k = 0; k < run; k++)
                            {
                                _ = sb.Append(' ');
                            }

                            i += run;
                            if (run >= quoteCount)
                            {
                                i--;
                                break;
                            }

                            continue;
                        }

                        _ = sb.Append(src[i] == '\n' ? '\n' : ' ');
                        i++;
                    }

                    continue;
                }

                // C# verbatim string literal: @", $@", @$"
                var verbatimPrefix = (c == '@' && i + 1 < src.Length && src[i + 1] == '"') ? 2
                    : ((c == '$' && i + 2 < src.Length && src[i + 1] == '@' && src[i + 2] == '"')
                        || (c == '@' && i + 2 < src.Length && src[i + 1] == '$' && src[i + 2] == '"')) ? 3
                    : 0;
                if (verbatimPrefix > 0)
                {
                    for (var k = 0; k < verbatimPrefix; k++)
                    {
                        _ = sb.Append(' ');
                    }

                    i += verbatimPrefix;
                    while (i < src.Length)
                    {
                        if (src[i] == '"')
                        {
                            _ = sb.Append(' ');
                            if (i + 1 < src.Length && src[i + 1] == '"')
                            {
                                _ = sb.Append(' ');
                                i += 2;
                                continue;
                            }

                            break;
                        }

                        _ = sb.Append(src[i] == '\n' ? '\n' : ' ');
                        i++;
                    }

                    continue;
                }
            }
            else if (c == '`')
            {
                _ = sb.Append(' ');
                inTemplate = true;
                continue;
            }

            // Single-line string or char literal.
            if (c is '"' or '\'')
            {
                var quote = c;
                _ = sb.Append(' ');
                i++;
                while (i < src.Length && src[i] != '\n')
                {
                    if (src[i] == '\\' && i + 1 < src.Length && src[i + 1] != '\n')
                    {
                        _ = sb.Append("  ");
                        i += 2;
                        continue;
                    }

                    _ = sb.Append(' ');
                    if (src[i] == quote)
                    {
                        break;
                    }

                    i++;
                }

                if (i < src.Length && src[i] == '\n')
                {
                    _ = sb.Append('\n');
                }

                continue;
            }

            _ = sb.Append(c);
        }

        return sb.ToString();
    }

    private static void CheckCSharp(string file, string text, CommentConfig config, List<Finding> findings)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var inProseTag = false;
        var proseStartLine = 0;
        var proseLines = 0;
        var inCode = false;
        var inExample = false;
        var inXmlFence = false;
        var inlineStartLine = 0;
        var inlineRun = 0;
        var inlineInFence = false;

        void FlushProse()
        {
            if (config.MaxDocProseLines > 0 && proseLines > config.MaxDocProseLines)
            {
                findings.Add(new(
                    file,
                    proseStartLine,
                    "DC011",
                    Severity.Warning,
                    $"XML doc prose is {proseLines} lines (budget {config.MaxDocProseLines}); keep a narrow paragraph, show behaviour with <code> examples, and link to docs/<topic>.md#<heading>"));
            }

            inProseTag = false;
            proseLines = 0;
            inXmlFence = false;
        }

        void FlushInline()
        {
            if (config.MaxInlineLines > 0 && inlineRun > config.MaxInlineLines)
            {
                findings.Add(new(
                    file,
                    inlineStartLine,
                    "DC011",
                    Severity.Warning,
                    $"inline comment is {inlineRun} lines (budget {config.MaxInlineLines}); keep it to a narrow paragraph or move design notes to docs/<topic>.md#<heading>"));
            }

            inlineRun = 0;
            inlineInFence = false;
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var lineNumber = i + 1;
            var trimmed = lines[i].TrimStart();

            if (trimmed.StartsWith("///", StringComparison.Ordinal))
            {
                FlushInline();
                var body = trimmed[3..].Trim();

                var openedCode = body.Contains("<code", StringComparison.OrdinalIgnoreCase);
                var closedCode = body.Contains("</code>", StringComparison.OrdinalIgnoreCase);
                var openedExample = body.Contains("<example", StringComparison.OrdinalIgnoreCase);
                var closedExample = body.Contains("</example>", StringComparison.OrdinalIgnoreCase);

                if (openedExample)
                {
                    inExample = true;
                }

                if (openedCode)
                {
                    inCode = true;
                }

                var openedProse = body.Contains("<summary", StringComparison.OrdinalIgnoreCase)
                    || body.Contains("<remarks", StringComparison.OrdinalIgnoreCase);
                var closedProse = body.Contains("</summary>", StringComparison.OrdinalIgnoreCase)
                    || body.Contains("</remarks>", StringComparison.OrdinalIgnoreCase);

                if (openedProse && !inProseTag)
                {
                    inProseTag = true;
                    proseStartLine = lineNumber;
                    proseLines = 0;
                    inXmlFence = false;
                }

                if (inProseTag && !inCode && !inExample)
                {
                    var withoutTags = XmlTag().Replace(body, string.Empty).Trim();
                    if (IsFence(withoutTags))
                    {
                        inXmlFence = !inXmlFence;
                    }
                    else if (!inXmlFence && withoutTags.Length > 0)
                    {
                        if (proseLines == 0)
                        {
                            CheckBoilerplateDoc(file, lineNumber, withoutTags, findings);
                        }

                        proseLines++;
                    }
                }

                if (closedProse && inProseTag)
                {
                    FlushProse();
                }

                if (closedCode)
                {
                    inCode = false;
                }

                if (closedExample)
                {
                    inExample = false;
                }

                continue;
            }

            if (inProseTag)
            {
                FlushProse();
            }

            inCode = false;
            inExample = false;

            if (trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                var body = trimmed[2..].Trim();

                if (IsFence(body))
                {
                    inlineInFence = !inlineInFence;
                    continue;
                }

                if (inlineInFence)
                {
                    continue;
                }

                if (IsBanner(body))
                {
                    findings.Add(new(file, lineNumber, "DC013", Severity.Warning, "ASCII divider banner comment; let structure and headings carry organisation"));
                    FlushInline();
                    continue;
                }

                if (IsDirective(body))
                {
                    FlushInline();
                    continue;
                }

                if (inlineRun == 0)
                {
                    inlineStartLine = lineNumber;
                }

                inlineRun++;
                continue;
            }

            FlushInline();
        }

        if (inProseTag)
        {
            FlushProse();
        }

        FlushInline();
    }

    private static void CheckJsTs(string file, string text, CommentConfig config, List<Finding> findings)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var inJsDoc = false;
        var jsDocStartLine = 0;
        var jsDocProseLines = 0;
        var jsDocInTag = false;
        var jsDocInFence = false;
        var inlineStartLine = 0;
        var inlineRun = 0;
        var inlineInFence = false;

        void FlushJsDoc()
        {
            if (config.MaxDocProseLines > 0 && jsDocProseLines > config.MaxDocProseLines)
            {
                findings.Add(new(
                    file,
                    jsDocStartLine,
                    "DC011",
                    Severity.Warning,
                    $"JSDoc prose is {jsDocProseLines} lines (budget {config.MaxDocProseLines}); keep a narrow paragraph, show behaviour with @example blocks, and link to docs/<topic>.md#<heading>"));
            }

            inJsDoc = false;
            jsDocProseLines = 0;
            jsDocInTag = false;
            jsDocInFence = false;
        }

        void FlushInline()
        {
            if (config.MaxInlineLines > 0 && inlineRun > config.MaxInlineLines)
            {
                findings.Add(new(
                    file,
                    inlineStartLine,
                    "DC011",
                    Severity.Warning,
                    $"inline comment is {inlineRun} lines (budget {config.MaxInlineLines}); keep it to a narrow paragraph or move design notes to docs/<topic>.md#<heading>"));
            }

            inlineRun = 0;
            inlineInFence = false;
        }

        void ProcessJsDocBody(int lineNumber, string body)
        {
            if (IsFence(body))
            {
                jsDocInFence = !jsDocInFence;
                return;
            }

            if (jsDocInFence)
            {
                return;
            }

            if (body.StartsWith('@', StringComparison.Ordinal))
            {
                jsDocInTag = true;
                return;
            }

            if (!jsDocInTag && body.Length > 0)
            {
                if (jsDocProseLines == 0)
                {
                    CheckBoilerplateDoc(file, lineNumber, body, findings);
                }

                jsDocProseLines++;
            }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var lineNumber = i + 1;
            var trimmed = lines[i].TrimStart();

            if (!inJsDoc && trimmed.StartsWith("/**", StringComparison.Ordinal))
            {
                FlushInline();
                inJsDoc = true;
                jsDocStartLine = lineNumber;
                jsDocProseLines = 0;
                jsDocInTag = false;
                jsDocInFence = false;

                var body = trimmed[3..];
                var closesOnSameLine = body.Contains("*/", StringComparison.Ordinal);
                if (closesOnSameLine)
                {
                    body = body[..body.IndexOf("*/", StringComparison.Ordinal)];
                }

                ProcessJsDocBody(lineNumber, body.Trim());

                if (closesOnSameLine)
                {
                    FlushJsDoc();
                }

                continue;
            }

            if (inJsDoc)
            {
                var closeIdx = trimmed.IndexOf("*/", StringComparison.Ordinal);
                var segment = closeIdx >= 0 ? trimmed[..closeIdx] : trimmed;
                ProcessJsDocBody(lineNumber, segment.TrimStart('*').Trim());

                if (closeIdx >= 0)
                {
                    FlushJsDoc();
                }

                continue;
            }

            if (trimmed.StartsWith("//", StringComparison.Ordinal))
            {
                var body = trimmed[2..].Trim();

                if (IsFence(body))
                {
                    inlineInFence = !inlineInFence;
                    continue;
                }

                if (inlineInFence)
                {
                    continue;
                }

                if (IsBanner(body))
                {
                    findings.Add(new(file, lineNumber, "DC013", Severity.Warning, "ASCII divider banner comment; let structure and headings carry organisation"));
                    FlushInline();
                    continue;
                }

                if (IsDirective(body))
                {
                    FlushInline();
                    continue;
                }

                if (inlineRun == 0)
                {
                    inlineStartLine = lineNumber;
                }

                inlineRun++;
                continue;
            }

            FlushInline();
        }

        if (inJsDoc)
        {
            FlushJsDoc();
        }

        FlushInline();
    }

    private static bool IsFence(string body) =>
        body.StartsWith("```", StringComparison.Ordinal) || body.StartsWith("~~~", StringComparison.Ordinal);

    private static void CheckBoilerplateDoc(string file, int line, string firstLine, List<Finding> findings)
    {
        if (BoilerplateDoc().IsMatch(firstLine))
        {
            findings.Add(new(file, line, "DC013", Severity.Warning, $"boilerplate or placeholder doc summary: '{firstLine}'; state the contract or remove it"));
        }
    }

    private static bool IsBanner(string body) => BannerRule().IsMatch(body);

    private static bool IsDirective(string body) =>
        body.StartsWith("Stryker ", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("<auto-generated", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("ReSharper ", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("#:", StringComparison.Ordinal)
        || body.StartsWith("eslint-", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("@ts-", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("biome-ignore", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("prettier-ignore", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("istanbul ignore", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("v8 ignore", StringComparison.OrdinalIgnoreCase)
        || body.StartsWith("c8 ignore", StringComparison.OrdinalIgnoreCase);

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex XmlTag();

    [GeneratedRegex(@"^(?:(?:TODO|TBD|FIXME)\b|Initializes a new instance of\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BoilerplateDoc();

    [GeneratedRegex(@"^(?:[=\-*#~]{4,}|[=\-*#~]{4,}\s+\S.*?\s+[=\-*#~]{4,})$", RegexOptions.CultureInvariant)]
    private static partial Regex BannerRule();

    [GeneratedRegex(@"(?<![A-Za-z0-9_./:-])((?:\.\./)*docs/[A-Za-z0-9_./()-]+\.mdx?(?:#[^\s""'<>`()\[\]]+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex DocRef();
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

    /// <summary>GitHub-style heading anchors for every ATX and Setext heading outside fenced code blocks.</summary>
    public static HashSet<string> Headings(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? fence = null;

        void AddHeading(string rawHeading)
        {
            var baseSlug = Slug(rawHeading);
            if (baseSlug.Length == 0)
            {
                return;
            }

            var candidate = baseSlug;
            var suffix = 1;
            while (!result.Add(candidate))
            {
                candidate = $"{baseSlug}-{suffix++}";
            }
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (fence is null && Fence().Match(trimmed) is { Success: true } open)
            {
                fence = open.Value;
                continue;
            }

            if (fence is not null)
            {
                if (Fence().Match(trimmed) is { Success: true } close && close.Value[0] == fence[0] && close.Value.Length >= fence.Length && trimmed[close.Length..].Trim().Length == 0)
                {
                    fence = null;
                }

                continue;
            }

            if (AtxHeading().Match(lines[i]) is { Success: true } match)
            {
                AddHeading(match.Groups[1].Value);
                continue;
            }

            if (trimmed.Length > 0
                && !trimmed.StartsWith('>', StringComparison.Ordinal)
                && !ListItem().IsMatch(trimmed)
                && i + 1 < lines.Length
                && SetextUnderline().IsMatch(lines[i + 1]))
            {
                AddHeading(trimmed);
                i++;
            }
        }

        return result;
    }

    private static string Slug(string heading)
    {
        var text = InlineLink().Replace(heading, "$1");
        text = HtmlTag().Replace(text, string.Empty);
        text = UnderscoreEmphasis().Replace(text, "$1");
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            if (char.IsLetterOrDigit(c) || c is '-' or '_')
            {
                _ = builder.Append(c);
            }
            else if (c == ' ')
            {
                _ = builder.Append('-');
            }
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"(?<!\w)_+(.+?)_+(?!\w)")]
    private static partial Regex UnderscoreEmphasis();

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(.+?)\s*#*\s*$")]
    private static partial Regex AtxHeading();

    [GeneratedRegex(@"^\s{0,3}(?:=+|-+)\s*$")]
    private static partial Regex SetextUnderline();

    [GeneratedRegex(@"^(?:[-*+]|\d+[.)])\s+")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex InlineLink();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTag();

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
