#:property PublishAot=false
// Conformance checker for repositories adopting umbound/foundations.
//
// Usage:
//   dotnet run <path>/check-conformance.cs -- [--repo <dir>] [--expected-sha <40-hex>] [--base-packages <path>]
//       [--require-answers] [--stack dotnet|ts-ui|fullstack] [--ts-dir <rel>]
//
// Verifies that a consuming repository remains aligned with its declared Copier answers, pinned foundations commit,
// required Paket tooling (.NET), base-packages.json policy, Paket's framework list against the projects' frameworks,
// solution format (.slnx), shared imports, and TS UI baseline.
//
// Answers come from .copier/*.yml, one file per applied template (repo, dotnet-solution, dotnet-library-<name>,
// dotnet-cli-<name>, ts-project[-<dir>]), and from the single template's .copier-answers.yml in repositories not yet migrated.

using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

var repoDir = Directory.GetCurrentDirectory();
string? expectedSha = null;
string? explicitBasePackages = null;
var requireAnswers = false;
string? explicitStack = null;
string? explicitTsDir = null;

for (var i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--repo" when i + 1 < args.Length:
            repoDir = Path.GetFullPath(args[++i]);
            break;
        case "--expected-sha" when i + 1 < args.Length:
            expectedSha = args[++i].Trim();
            break;
        case "--base-packages" when i + 1 < args.Length:
            explicitBasePackages = Path.GetFullPath(args[++i]);
            break;
        case "--require-answers":
            requireAnswers = true;
            break;
        case "--stack" when i + 1 < args.Length:
            explicitStack = args[++i].Trim();
            break;
        case "--ts-dir" when i + 1 < args.Length:
            explicitTsDir = args[++i].Trim();
            break;
        default:
            Console.Error.WriteLine($"Unknown argument: {args[i]}");
            return 2;
    }
}

if (!Directory.Exists(repoDir))
{
    Console.Error.WriteLine($"Repository directory not found: {repoDir}");
    return 2;
}

var findings = new List<string>();
var notes = new List<string>();
// Each answers file, with its path relative to the repository. The single template's file comes first.
var answerFiles = new List<(string Source, Dictionary<string, string> Values)>();
var legacyAnswersPath = Path.Combine(repoDir, ".copier-answers.yml");
if (File.Exists(legacyAnswersPath))
{
    answerFiles.Add((".copier-answers.yml", ReadAnswers(legacyAnswersPath)));
}

var answersDir = Path.Combine(repoDir, ".copier");
if (Directory.Exists(answersDir))
{
    foreach (var file in Directory.EnumerateFiles(answersDir, "*.yml").Order(StringComparer.Ordinal))
    {
        answerFiles.Add(($".copier/{Path.GetFileName(file)}", ReadAnswers(file)));
    }
}

if (answerFiles.Count == 0 && requireAnswers)
{
    findings.Add("No Copier answers found: expected .copier/<template>.yml files (or .copier-answers.yml).");
}

// Repository-wide answers: the repo template's, else the single template's, else any file that sets the key.
var answers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
foreach (var (_, values) in answerFiles
    .OrderBy(static f => TemplateOf(f) == "repo" ? 0 : f.Source == ".copier-answers.yml" ? 1 : 2))
{
    foreach (var (key, value) in values)
    {
        _ = answers.TryAdd(key, value);
    }
}

var libraries = answerFiles.Where(static f => TemplateOf(f) == "dotnet-library").ToList();
var clis = answerFiles.Where(static f => TemplateOf(f) == "dotnet-cli").ToList();
var tsProjects = answerFiles.Where(static f => TemplateOf(f) == "ts-project").ToList();

var hasDotnetFiles = File.Exists(Path.Combine(repoDir, "Directory.Build.props"))
    || File.Exists(Path.Combine(repoDir, "global.json"))
    || Directory.EnumerateFiles(repoDir, "*.slnx", SearchOption.TopDirectoryOnly).Any()
    || Directory.EnumerateFiles(repoDir, "*.sln", SearchOption.TopDirectoryOnly).Any();

// Every TypeScript project: one per ts-project answers file, else the declared or detected folder.
List<string> tsDirs = explicitTsDir is not null
    ? [explicitTsDir]
    : tsProjects.Count > 0
        ? [.. tsProjects.Select(static f => f.Values.TryGetValue("ts_dir", out var d) && d.Length > 0 ? d : ".").Distinct()]
        : [
            (answers.TryGetValue("ts_dir", out var configuredTsDir) && configuredTsDir.Length > 0 ? configuredTsDir : null)
            ?? (File.Exists(Path.Combine(repoDir, "frontend", "package.json")) ? "frontend" : "."),
        ];

var hasTsFiles = tsDirs.Any(d => File.Exists(Path.Combine(repoDir, d, "tsconfig.json")));

var stack = explicitStack
    ?? (answers.TryGetValue("stack", out var declaredStack) && declaredStack.Length > 0 ? declaredStack : null)
    ?? (hasDotnetFiles && hasTsFiles ? "fullstack" : hasDotnetFiles ? "dotnet" : hasTsFiles ? "ts-ui" : "unknown");

if (stack == "unknown")
{
    findings.Add("Could not detect stack (.NET or TypeScript). Pass --stack or apply the repo template (.copier/repo.yml).");
}

var checkDotnet = stack is "dotnet" or "fullstack";
var checkTs = stack is "ts-ui" or "fullstack";

var observedShas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

// Every answers file that records the pin must agree with every other pin.
foreach (var (source, values) in answerFiles)
{
    if (!values.TryGetValue("foundations_sha", out var answersSha) || answersSha.Length == 0)
    {
        continue;
    }

    if (!IsFullSha(answersSha))
    {
        findings.Add($"{source} foundations_sha '{answersSha}' is not a 40-character commit SHA.");
    }
    else
    {
        observedShas[source] = answersSha;
    }
}

if (checkDotnet)
{
    var basePackagesPath = ResolveBasePackagesPath(repoDir, explicitBasePackages);
    // Package scopes in base-packages.json (cli, ...) follow the shapes of the projects the repository declares.
    var archetypes = answerFiles
        .Where(static f => TemplateOf(f) is "dotnet-library" or "single")
        .Select(static f => f.Values.TryGetValue("dotnet_archetype", out var a) && a.Length > 0 ? a : "library")
        .ToHashSet(StringComparer.OrdinalIgnoreCase);
    if (archetypes.Count == 0)
    {
        _ = archetypes.Add("library");
    }

    // A dotnet-cli project needs the cli-scoped base packages, whatever the libraries are.
    if (clis.Count > 0)
    {
        _ = archetypes.Add("cli");
    }

    CheckDotnetConformance(repoDir, answers, archetypes, basePackagesPath, findings, notes, observedShas);
    CheckProjects(repoDir, [.. libraries.Select(static f => (f.Source, f.Values.GetValueOrDefault("library_name")))], "library_name", findings);
    CheckProjects(repoDir, [.. clis.Select(static f => (f.Source, f.Values.GetValueOrDefault("cli_name")))], "cli_name", findings);
    CheckClis(repoDir, clis, findings);
}

if (checkTs)
{
    foreach (var tsDir in tsDirs)
    {
        CheckTsConformance(repoDir, Path.GetFullPath(Path.Combine(repoDir, tsDir)), tsDir, findings, observedShas);
    }
}

CheckWorkflowPins(repoDir, findings, observedShas);
CheckGitPins(repoDir, findings);

var distinctShas = observedShas.Values.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
if (distinctShas.Count > 1)
{
    var detail = string.Join(", ", observedShas.Select(kv => $"{kv.Key}={kv.Value[..7]}"));
    findings.Add($"Foundations commit SHA mismatch across files: {detail}. Pin one SHA everywhere.");
}

if (expectedSha is not null)
{
    if (!IsFullSha(expectedSha))
    {
        Console.Error.WriteLine($"--expected-sha '{expectedSha}' is not a 40-character commit SHA.");
        return 2;
    }

    foreach (var (source, sha) in observedShas)
    {
        if (!string.Equals(sha, expectedSha, StringComparison.OrdinalIgnoreCase))
        {
            findings.Add($"{source} pins {sha[..7]}, expected {expectedSha[..7]}.");
        }
    }
}

if (findings.Count == 0)
{
    var shaSummary = distinctShas.Count == 1 ? $" (pin {distinctShas[0][..7]})" : string.Empty;
    Console.WriteLine($"Conformance OK [{stack}]{shaSummary}: {repoDir}");
    foreach (var note in notes)
    {
        Console.WriteLine($"  note: {note}");
    }

    return 0;
}

Console.Error.WriteLine($"Conformance failed [{stack}] for {repoDir} ({findings.Count} issue(s)):");
foreach (var finding in findings)
{
    Console.Error.WriteLine($"  - {finding}");
}

foreach (var note in notes)
{
    Console.Error.WriteLine($"  note: {note}");
}

return 1;

static string? ResolveBasePackagesPath(string repoDir, string? explicitPath)
{
    if (explicitPath is not null)
    {
        return File.Exists(explicitPath) ? explicitPath : null;
    }

    string[] candidates =
    [
        Path.Combine(repoDir, "paket-files", "build", "github.com", "umbound", "foundations", "dotnet", "base-packages.json"),
        Path.Combine(repoDir, "paket-files", "build", "umbound", "foundations", "dotnet", "base-packages.json"),
        Path.Combine(repoDir, "paket-files", "build", "github.com", "rtkelly-labs", "foundations", "dotnet", "base-packages.json"),
        Path.Combine(repoDir, "paket-files", "build", "rtkelly-labs", "foundations", "dotnet", "base-packages.json"),
    ];
    return candidates.FirstOrDefault(File.Exists);
}

static string ExtractBuildGroup(string depsText) =>
    Regex.Match(depsText, @"^\s*group\s+Build\s*$(?<body>.*?)(?=^\s*group\s|\z)",
        RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase).Groups["body"].Value;

static MatchCollection MatchFoundationsGitPins(string buildGroup) =>
    Regex.Matches(buildGroup, @"^\s*git\s+https://github\.com/(?:umbound|rtkelly-labs)/foundations(?:\.git)?\s+([0-9a-fA-F]{40})(?:\s|$)", RegexOptions.Multiline);

static void CheckDotnetConformance(
    string repoDir,
    Dictionary<string, string> answers,
    HashSet<string> archetypes,
    string? basePackagesPath,
    List<string> findings,
    List<string> notes,
    Dictionary<string, string> observedShas)
{
    // 1. Paket is required for .NET repositories.
    var paketDepsPath = Path.Combine(repoDir, "paket.dependencies");
    if (!File.Exists(paketDepsPath))
    {
        findings.Add("Missing paket.dependencies. Paket is required for .NET repositories.");
    }
    else
    {
        var depsText = File.ReadAllText(paketDepsPath);
        var buildGroup = ExtractBuildGroup(depsText);
        var gitMatches = MatchFoundationsGitPins(buildGroup);
        var githubMatches = Regex.Matches(
            depsText,
            @"github\s+(?:umbound|rtkelly-labs)/foundations:([0-9a-fA-F]{40})\s+dotnet/",
            RegexOptions.Multiline);
        var paketShas = gitMatches.Select(static m => m.Groups[1].Value)
            .Concat(githubMatches.Select(static m => m.Groups[1].Value))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (paketShas.Count == 0)
        {
            findings.Add("paket.dependencies does not pin umbound/foundations (<40-char-sha>) under group Build.");
        }
        else if (paketShas.Count > 1)
        {
            findings.Add($"paket.dependencies pins multiple foundations SHAs: {string.Join(", ", paketShas.Select(s => s[..7]))}.");
        }
        else
        {
            observedShas["paket.dependencies"] = paketShas[0];
        }

        if (basePackagesPath is not null)
        {
            CheckPaketBasePackages(depsText, basePackagesPath, archetypes, answers, findings, notes);
        }

        CheckProjectFrameworks(repoDir, depsText, findings);
    }

    var dotnetToolsPath = Path.Combine(repoDir, ".config", "dotnet-tools.json");
    if (!File.Exists(dotnetToolsPath))
    {
        findings.Add("Missing .config/dotnet-tools.json declaring the local Paket tool.");
    }
    else
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(dotnetToolsPath));
            if (!doc.RootElement.TryGetProperty("tools", out var tools) || !tools.TryGetProperty("paket", out _))
            {
                findings.Add(".config/dotnet-tools.json does not declare the 'paket' tool.");
            }
        }
        catch (JsonException ex)
        {
            findings.Add($"Invalid .config/dotnet-tools.json: {ex.Message}");
        }
    }

    // 2. Shared MSBuild imports.
    var propsPath = Path.Combine(repoDir, "Directory.Build.props");
    if (!File.Exists(propsPath))
    {
        findings.Add("Missing Directory.Build.props.");
    }
    else
    {
        var propsText = File.ReadAllText(propsPath);
        if (!propsText.Contains("foundations/dotnet/Common.props", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add("Directory.Build.props must import foundations/dotnet/Common.props.");
        }
    }

    var targetsPath = Path.Combine(repoDir, "Directory.Build.targets");
    if (!File.Exists(targetsPath))
    {
        findings.Add("Missing Directory.Build.targets importing foundations/dotnet/Common.targets.");
    }
    else
    {
        var targetsText = File.ReadAllText(targetsPath);
        if (!targetsText.Contains("foundations/dotnet/Common.targets", StringComparison.OrdinalIgnoreCase))
        {
            findings.Add("Directory.Build.targets must import foundations/dotnet/Common.targets.");
        }
    }

    // 3. Repo-root SDK & analyzer config files.
    var globalJsonPath = Path.Combine(repoDir, "global.json");
    if (!File.Exists(globalJsonPath))
    {
        findings.Add("Missing global.json at repository root.");
    }
    else
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(globalJsonPath));
            var runner = doc.RootElement.TryGetProperty("test", out var test)
                && test.TryGetProperty("runner", out var r)
                ? r.GetString()
                : null;
            if (!string.Equals(runner, "Microsoft.Testing.Platform", StringComparison.Ordinal))
            {
                findings.Add("global.json must set test.runner to 'Microsoft.Testing.Platform'.");
            }
        }
        catch (JsonException ex)
        {
            findings.Add($"Invalid global.json: {ex.Message}");
        }
    }

    if (!File.Exists(Path.Combine(repoDir, ".globalconfig")))
    {
        findings.Add("Missing .globalconfig at repository root.");
    }

    if (!File.Exists(Path.Combine(repoDir, ".editorconfig")))
    {
        findings.Add("Missing .editorconfig at repository root.");
    }

    // 4. Solution format (.slnx).
    var solutionFormat = answers.TryGetValue("solution_format", out var fmt) && fmt.Length > 0 ? fmt : "slnx";
    if (string.Equals(solutionFormat, "slnx", StringComparison.OrdinalIgnoreCase))
    {
        var legacySln = Directory.EnumerateFiles(repoDir, "*.sln", SearchOption.TopDirectoryOnly).ToList();
        if (legacySln.Count > 0)
        {
            findings.Add($"Legacy .sln file(s) found ({string.Join(", ", legacySln.Select(Path.GetFileName))}); expected .slnx.");
        }

        var slnx = Directory.EnumerateFiles(repoDir, "*.slnx", SearchOption.TopDirectoryOnly).ToList();
        if (slnx.Count == 0)
        {
            findings.Add("No .slnx solution file found at repository root.");
        }
    }
}

static void CheckPaketBasePackages(
    string depsText,
    string basePackagesPath,
    HashSet<string> archetypes,
    Dictionary<string, string> answers,
    List<string> findings,
    List<string> notes)
{
    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var packages = new Dictionary<string, (string Op, string Version, bool LowestMatchingFalse, string RawLine)>(StringComparer.OrdinalIgnoreCase);

    foreach (var raw in depsText.Split('\n'))
    {
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('#', StringComparison.Ordinal))
        {
            continue;
        }

        // Stop at the first named group; base packages live in the Main group (Option B).
        if (Regex.IsMatch(line, @"^group\s+\S+", RegexOptions.IgnoreCase))
        {
            break;
        }

        // framework takes a comma-separated list, such as `framework: net10.0, net11.0, netstandard2.0`.
        var headerMatch = Regex.Match(line, @"^(storage|strategy|lowest_matching|framework)\s*:\s*(.+)$", RegexOptions.IgnoreCase);
        if (headerMatch.Success)
        {
            headers[headerMatch.Groups[1].Value] = headerMatch.Groups[2].Value.Trim();
            continue;
        }

        var nugetMatch = Regex.Match(line, @"^nuget\s+([A-Za-z0-9_.-]+)(?:\s+(==|=|~>|>=|<=|>|<)\s*([0-9]+(?:\.[0-9]+)*))?(.*)$", RegexOptions.IgnoreCase);
        if (nugetMatch.Success)
        {
            var id = nugetMatch.Groups[1].Value;
            var op = nugetMatch.Groups[2].Value;
            var ver = nugetMatch.Groups[3].Value;
            var rest = nugetMatch.Groups[4].Value;
            var hasLowestFalse = Regex.IsMatch(rest, @"lowest_matching\s*:\s*false", RegexOptions.IgnoreCase);

            if (op == "==")
            {
                findings.Add($"paket.dependencies uses conflict override '==' for {id}; use '=' for an exact pin.");
            }

            if (op == "~>" && !hasLowestFalse)
            {
                findings.Add($"paket.dependencies floats {id} with '~>' without 'lowest_matching: false' (file-wide lowest_matching: true would pin it to the floor).");
            }

            packages[id] = (op, ver, hasLowestFalse, line);
        }
    }

    using var doc = JsonDocument.Parse(File.ReadAllText(basePackagesPath));
    var root = doc.RootElement;

    if (root.TryGetProperty("headers", out var expectedHeaders))
    {
        foreach (var prop in expectedHeaders.EnumerateObject())
        {
            var expectedValue = prop.Value.GetString() ?? string.Empty;
            if (string.Equals(prop.Name, "framework", StringComparison.OrdinalIgnoreCase))
            {
                CheckFrameworkHeader(headers.GetValueOrDefault("framework"), expectedValue, answers, findings);
                continue;
            }

            if (!headers.TryGetValue(prop.Name, out var actualValue))
            {
                findings.Add($"paket.dependencies is missing Main-group header '{prop.Name}: {expectedValue}'.");
            }
            else if (!string.Equals(actualValue, expectedValue, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add($"paket.dependencies sets '{prop.Name}: {actualValue}', expected '{prop.Name}: {expectedValue}'.");
            }
        }
    }

    if (root.TryGetProperty("packages", out var basePackages))
    {
        foreach (var pkg in basePackages.EnumerateArray())
        {
            var id = pkg.GetProperty("id").GetString() ?? string.Empty;
            var mode = pkg.GetProperty("mode").GetString() ?? "pinned";
            var baselineVerStr = pkg.GetProperty("version").GetString() ?? string.Empty;
            var scope = pkg.TryGetProperty("scope", out var s) ? s.GetString() ?? "all" : "all";

            var applies = string.Equals(scope, "all", StringComparison.OrdinalIgnoreCase)
                || archetypes.Contains(scope);

            if (!applies && !packages.ContainsKey(id))
            {
                continue;
            }

            if (!packages.TryGetValue(id, out var actual))
            {
                findings.Add($"paket.dependencies is missing required base package '{id}' (baseline {baselineVerStr}).");
                continue;
            }

            if (mode == "pinned" && actual.Op != "=")
            {
                findings.Add($"paket.dependencies must pin '{id}' with '=' (found '{actual.RawLine}').");
            }
            else if (mode == "floating" && actual.Op != "~>" && actual.Op != "=")
            {
                findings.Add($"paket.dependencies should float '{id}' with '~> {baselineVerStr} lowest_matching: false' (found '{actual.RawLine}').");
            }

            if (TryParseVersion(actual.Version, out var actualVer) && TryParseVersion(baselineVerStr, out var baselineVer))
            {
                if (actualVer < baselineVer)
                {
                    findings.Add($"paket.dependencies has '{id}' at {actual.Version}, which is behind the foundations baseline {baselineVerStr}.");
                }
                else if (actualVer > baselineVer)
                {
                    notes.Add($"'{id}' is ahead of foundations baseline ({actual.Version} > {baselineVerStr}); promote to foundations once proven.");
                }
            }
        }
    }

    if (root.TryGetProperty("coupledPairs", out var pairs))
    {
        foreach (var pair in pairs.EnumerateArray())
        {
            var ids = pair.EnumerateArray().Select(e => e.GetString() ?? string.Empty).Where(static x => x.Length > 0).ToList();
            if (ids.Count < 2)
            {
                continue;
            }

            var present = ids.Where(packages.ContainsKey).ToList();
            if (present.Count > 0 && present.Count < ids.Count)
            {
                var missing = ids.Except(present, StringComparer.OrdinalIgnoreCase);
                findings.Add($"paket.dependencies declares {string.Join(", ", present)} without coupled package(s): {string.Join(", ", missing)}.");
            }
        }
    }
}

// The Main group restricts Paket to the frameworks the repository builds. Without target_frameworks in the answers that
// is base-packages.json's framework alone; with it, exactly the declared list, which must keep the baseline: a project
// that names no framework builds it.
static void CheckFrameworkHeader(string? actual, string baseline, Dictionary<string, string> answers, List<string> findings)
{
    var baselineSet = ParseFrameworks(baseline);
    var answered = answers.TryGetValue("target_frameworks", out var answer) && answer.Length > 0;
    var declared = answered && answer is not null ? answer : baseline;
    var declaredSet = ParseFrameworks(declared);
    var expected = string.Join(", ", declaredSet);

    var missingBaseline = baselineSet.Except(declaredSet, StringComparer.OrdinalIgnoreCase).ToList();
    if (missingBaseline.Count > 0)
    {
        findings.Add($"target_frameworks '{declared}' must include {string.Join(", ", missingBaseline)}: every project that names no framework builds it.");
    }

    if (actual is null)
    {
        findings.Add($"paket.dependencies is missing Main-group header 'framework: {expected}'.");
    }
    else if (!ParseFrameworks(actual).SetEquals(declaredSet))
    {
        var source = answered ? " (target_frameworks in .copier/dotnet-solution.yml)" : "";
        findings.Add($"paket.dependencies sets 'framework: {actual}', expected 'framework: {expected}'{source}.");
    }
}

static SortedSet<string> ParseFrameworks(string value) =>
    new(value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);

// A project that targets a framework the Main group's restriction leaves out builds with no packages from it at all, and
// a TargetFrameworks list is ignored unless Common.props can defer its default framework to
// Common.TargetFramework.targets. Both fail silently, so both are findings. Every project and Directory.Build.props is
// read for TargetFrameworks; only those with a paket.references (and every Directory.Build.props) are held to the
// Paket list. MSBuild expressions are skipped.
static void CheckProjectFrameworks(string repoDir, string depsText, List<string> findings)
{
    var mainGroup = Regex.Match(depsText, @"\A(?<body>.*?)(?=^\s*group\s|\z)", RegexOptions.Multiline | RegexOptions.Singleline).Groups["body"].Value;
    var header = Regex.Match(mainGroup, @"^\s*framework\s*:\s*(.+)$", RegexOptions.Multiline | RegexOptions.IgnoreCase);
    var restricted = header.Success ? ParseFrameworks(header.Groups[1].Value) : null;
    var buildGroup = ExtractBuildGroup(depsText);
    var hasDeferral = MatchFoundationsGitPins(buildGroup).Count > 0
        || Regex.IsMatch(buildGroup, @"^\s*github\s+umbound/foundations:\S+\s+dotnet/Common\.TargetFramework\.targets(\s|$)", RegexOptions.Multiline);
    string? multiTargeting = null;

    foreach (var path in EnumerateBuildFiles(repoDir))
    {
        var relative = Path.GetRelativePath(repoDir, path).Replace('\\', '/');
        var isProps = Path.GetFileName(path).Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase);
        var usesPaket = isProps || File.Exists(Path.Combine(Path.GetDirectoryName(path)!, "paket.references"));

        if (LoadProject(path, relative, findings) is not { } doc)
        {
            continue;
        }

        foreach (var element in doc.Descendants().Where(static e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks"))
        {
            if (element.Name.LocalName == "TargetFrameworks" && element.Value.Trim().Length > 0)
            {
                multiTargeting ??= relative;
            }

            foreach (var framework in element.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // A header entry of net11.0 also covers net11.0-windows.
                var moniker = framework.Split('-')[0];
                if (usesPaket && restricted is not null && !framework.Contains('$', StringComparison.Ordinal)
                    && !restricted.Contains(framework) && !restricted.Contains(moniker))
                {
                    findings.Add($"{relative} targets {framework}, which paket.dependencies' Main-group 'framework: {header.Groups[1].Value.Trim()}' leaves out, so it restores no packages. Add it to target_frameworks in .copier/dotnet-solution.yml and to that header.");
                }
            }
        }
    }

    if (multiTargeting is not null && !hasDeferral)
    {
        findings.Add($"{multiTargeting} sets TargetFrameworks, which Common.props' default framework silently overrides unless paket.dependencies lists dotnet/Common.TargetFramework.targets in group Build.");
    }
}

static IEnumerable<string> EnumerateBuildFiles(string dir)
{
    foreach (var file in Directory.EnumerateFiles(dir))
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || name.Equals("Directory.Build.props", StringComparison.OrdinalIgnoreCase))
        {
            yield return file;
        }
    }

    foreach (var sub in Directory.EnumerateDirectories(dir))
    {
        var name = Path.GetFileName(sub);
        if (name.StartsWith('.', StringComparison.Ordinal) || name is "bin" or "obj" or "paket-files" or "node_modules" or "temp" or "TestResults")
        {
            continue;
        }

        foreach (var file in EnumerateBuildFiles(sub))
        {
            yield return file;
        }
    }
}

static Dictionary<string, string> ReadAnswers(string path)
{
    // Copier writes answers as flat `key: value` lines; nothing here needs a YAML parser.
    var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var rawLine in File.ReadAllLines(path))
    {
        var line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith('#', StringComparison.Ordinal))
        {
            continue;
        }

        var colon = line.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            continue;
        }

        values[line[..colon].Trim()] = line[(colon + 1)..].Trim().Trim('\'', '"');
    }

    return values;
}

static string TemplateOf((string Source, Dictionary<string, string> Values) file) =>
    file.Values.TryGetValue("template", out var t) && t.Length > 0 ? t
        : file.Source == ".copier-answers.yml" ? "single"
        : "unknown";

// A template cannot edit files another owns, so each dotnet-library and dotnet-cli instance asks for two edits after
// copy: its projects in the .slnx, and its tests in the CI workflow. These rules fail until both are made.
static void CheckProjects(
    string repoDir, List<(string Source, string? Name)> projects, string nameKey, List<string> findings)
{
    if (projects.Count == 0)
    {
        return;
    }

    var solutionText = string.Join(
        "\n",
        Directory.EnumerateFiles(repoDir, "*.slnx", SearchOption.TopDirectoryOnly).Select(File.ReadAllText))
        .Replace('\\', '/');

    var workflowsDir = Path.Combine(repoDir, ".github", "workflows");
    List<string> dotnetWorkflows = Directory.Exists(workflowsDir)
        ? [.. Directory.EnumerateFiles(workflowsDir, "*.yml")
            .Select(File.ReadAllText)
            .Where(static text => text.Contains("foundations/.github/workflows/dotnet-ci.yml@", StringComparison.Ordinal))]
        : [];

    foreach (var (source, name) in projects)
    {
        if (string.IsNullOrEmpty(name))
        {
            findings.Add($"{source} does not record {nameKey}.");
            continue;
        }

        var project = $"src/{name}/{name}.csproj";
        var tests = $"tests/{name}.Tests/{name}.Tests.csproj";
        if (!File.Exists(Path.Combine(repoDir, project)))
        {
            findings.Add($"{source} declares {project}, which does not exist. Delete the answers file if the project is gone.");
            continue;
        }

        foreach (var path in new[] { project, tests })
        {
            if (File.Exists(Path.Combine(repoDir, path))
                && !solutionText.Contains($"\"{path}\"", StringComparison.OrdinalIgnoreCase))
            {
                findings.Add($"{path} is not in the solution. Run: dotnet sln add -s {path.Split('/')[0]} {path}");
            }
        }

        if (File.Exists(Path.Combine(repoDir, tests))
            && dotnetWorkflows.Count > 0
            && !dotnetWorkflows.Any(text => text.Contains(tests, StringComparison.OrdinalIgnoreCase)))
        {
            findings.Add($"{tests} is not in any dotnet-ci.yml test shard. Add it to the shards in the CI workflow.");
        }
    }
}

// A native CLI fails at runtime, not at build time, when code it calls is not AOT-safe. The analyzers catch that only
// in projects that set IsAotCompatible, so the CLI and every project it references, transitively, must set it. Test
// projects and netstandard projects (source generators, which cannot set it) are exempt.
static void CheckClis(string repoDir, List<(string Source, Dictionary<string, string> Values)> clis, List<string> findings)
{
    if (clis.Count == 0)
    {
        return;
    }

    var paketDepsPath = Path.Combine(repoDir, "paket.dependencies");
    if (File.Exists(paketDepsPath))
    {
        var buildGroup = ExtractBuildGroup(File.ReadAllText(paketDepsPath));
        if (MatchFoundationsGitPins(buildGroup).Count == 0)
        {
            foreach (var file in new[] { "dotnet/Common.Cli.props", "dotnet/scripts/cli-matrix.cs" })
            {
                if (!Regex.IsMatch(buildGroup, $@"^\s*github\s+umbound/foundations:\S+\s+{Regex.Escape(file)}(\s|$)", RegexOptions.Multiline))
                {
                    findings.Add($"paket.dependencies does not list {file} in group Build. Run: uvx copier update -a .copier/dotnet-solution.yml");
                }
            }
        }
    }

    var workflowsDir = Path.Combine(repoDir, ".github", "workflows");
    // The template writes the CLI's own workflow, so its absence is a finding even without a workflows folder.
    List<string> nativeWorkflows = Directory.Exists(workflowsDir)
        ? [.. Directory.EnumerateFiles(workflowsDir, "*.yml")
            .Select(File.ReadAllText)
            .Where(static text => text.Contains("foundations/.github/workflows/dotnet-cli-native.yml@", StringComparison.Ordinal))]
        : [];

    foreach (var (source, values) in clis)
    {
        if (!values.TryGetValue("cli_name", out var name) || name.Length == 0)
        {
            continue;
        }

        var project = $"src/{name}/{name}.csproj";
        var projectPath = Path.Combine(repoDir, project);
        if (!File.Exists(projectPath))
        {
            continue;
        }

        if (LoadProject(projectPath, project, findings) is not { } cli)
        {
            continue;
        }

        if (!IsAotCompatible(cli, projectPath, repoDir))
        {
            findings.Add($"{project} must set <IsAotCompatible>true</IsAotCompatible>.");
        }

        var elements = cli.Descendants().ToList();
        var import = elements.FindIndex(static e => e.Name.LocalName == "Import"
            && ((string?)e.Attribute("Project") ?? string.Empty).Replace('\\', '/').EndsWith("foundations/dotnet/Common.Cli.props", StringComparison.OrdinalIgnoreCase));
        var distribution = elements.FindIndex(static e => e.Name.LocalName == "CliDistribution");
        if (import < 0)
        {
            findings.Add($"{project} must import $(RepoRoot)paket-files/build/github.com/umbound/foundations/dotnet/Common.Cli.props.");
        }
        else if (distribution < 0 || distribution > import)
        {
            findings.Add($"{project} must set <CliDistribution> (aot, r2r or none) before it imports Common.Cli.props.");
        }

        CheckReferencesAotCompatible(repoDir, projectPath, project, findings);

        var tests = $"tests/{name}.Tests/{name}.Tests.csproj";
        var testsPath = Path.Combine(repoDir, tests);
        if (File.Exists(testsPath) && LoadProject(testsPath, tests, findings) is { } testProject
            && !testProject.Descendants().Any(static e => e.Name.LocalName == "JsonSerializerIsReflectionEnabledByDefault"
                && string.Equals(e.Value.Trim(), "false", StringComparison.OrdinalIgnoreCase)))
        {
            findings.Add($"{tests} must set <JsonSerializerIsReflectionEnabledByDefault>false</JsonSerializerIsReflectionEnabledByDefault>, so an in-memory test fails like the binary.");
        }

        if (!nativeWorkflows.Any(text => text.Contains(project, StringComparison.OrdinalIgnoreCase)))
        {
            findings.Add($"{source}: no workflow calls dotnet-cli-native.yml for {project}. Restore the template's .github/workflows/cli-<command>.yml.");
        }
    }
}

static void CheckReferencesAotCompatible(string repoDir, string cliPath, string cliRelative, List<string> findings)
{
    var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Path.GetFullPath(cliPath) };
    var queue = new Queue<(string Path, string Via)>();
    queue.Enqueue((Path.GetFullPath(cliPath), cliRelative));
    while (queue.Count > 0)
    {
        var (path, via) = queue.Dequeue();
        if (LoadProject(path, Relative(repoDir, path), findings) is not { } doc)
        {
            continue;
        }

        foreach (var reference in doc.Descendants().Where(static e => e.Name.LocalName == "ProjectReference"))
        {
            // An analyzer or source generator reference ships no code into the CLI.
            if (string.Equals((string?)reference.Attribute("OutputItemType"), "Analyzer", StringComparison.OrdinalIgnoreCase)
                || string.Equals((string?)reference.Attribute("ReferenceOutputAssembly"), "false", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var include = ((string?)reference.Attribute("Include") ?? string.Empty).Replace('\\', '/');
            if (include.Length == 0 || include.Contains("$(", StringComparison.Ordinal))
            {
                continue;
            }

            var target = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, include));
            if (!visited.Add(target))
            {
                continue;
            }

            var relative = Relative(repoDir, target);
            if (!File.Exists(target))
            {
                findings.Add($"{Relative(repoDir, path)} references {include}, which does not exist.");
                continue;
            }

            if (LoadProject(target, relative, findings) is not { } referenced || IsExemptFromAot(referenced, relative))
            {
                continue;
            }

            if (!IsAotCompatible(referenced, target, repoDir))
            {
                findings.Add($"{relative} must set <IsAotCompatible>true</IsAotCompatible>: the native CLI {cliRelative} references it (via {Relative(repoDir, path)}).");
            }

            queue.Enqueue((target, relative));
        }
    }

    static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}

static XDocument? LoadProject(string path, string relative, List<string> findings)
{
    try
    {
        return XDocument.Load(path);
    }
    catch (XmlException ex)
    {
        findings.Add($"Invalid {relative}: {ex.Message}");
        return null;
    }
}

// Test projects run on the JIT; netstandard projects cannot set IsAotCompatible.
static bool IsExemptFromAot(XDocument project, string relative)
{
    var name = Path.GetFileNameWithoutExtension(relative);
    if (relative.StartsWith("tests/", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".Tests", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".Specs", StringComparison.OrdinalIgnoreCase)
        || project.Descendants().Any(static e => e.Name.LocalName == "IsTestProject" && string.Equals(e.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase)))
    {
        return true;
    }

    // Exempt only when every target is netstandard: a project that also targets net11.0 can and must set it.
    var frameworks = project.Descendants()
        .Where(static e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks")
        .SelectMany(static e => e.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .ToList();
    return frameworks.Count > 0 && frameworks.All(static f => f.StartsWith("netstandard", StringComparison.OrdinalIgnoreCase));
}

// Set in the project, or, when the project does not set it at all, in a Directory.Build.props between it and the
// repository root. The last value in a file wins, as in MSBuild.
static bool IsAotCompatible(XDocument project, string projectPath, string repoDir)
{
    static bool? Value(XDocument doc) => doc.Descendants().LastOrDefault(static e => e.Name.LocalName == "IsAotCompatible") is { } e
        ? string.Equals(e.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase)
        : null;

    static bool Sets(XDocument doc) => Value(doc) == true;

    if (Value(project) is { } own)
    {
        return own;
    }

    var root = Path.GetFullPath(repoDir).TrimEnd(Path.DirectorySeparatorChar);
    for (var dir = Path.GetDirectoryName(Path.GetFullPath(projectPath)); dir is not null && dir.Length >= root.Length; dir = Path.GetDirectoryName(dir))
    {
        var props = Path.Combine(dir, "Directory.Build.props");
        if (File.Exists(props))
        {
            try
            {
                if (Sets(XDocument.Load(props)))
                {
                    return true;
                }
            }
            catch (XmlException)
            {
                // Reported elsewhere if it matters; an unreadable props file sets nothing here.
            }
        }
    }

    return false;
}

static bool TryParseVersion(string text, out Version version)
{
    var normalized = text.Contains('.', StringComparison.Ordinal) ? text : $"{text}.0";
    return Version.TryParse(normalized, out version!);
}

static void CheckTsConformance(
    string repoDir, string tsDirFull, string tsDirRelative, List<string> findings, Dictionary<string, string> observedShas)
{
    var prefix = tsDirRelative == "." ? string.Empty : $"{tsDirRelative}/";
    var pkgPath = Path.Combine(tsDirFull, "package.json");
    if (!File.Exists(pkgPath))
    {
        findings.Add($"Missing {prefix}package.json.");
    }
    else
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(pkgPath));
            var moduleType = doc.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (!string.Equals(moduleType, "module", StringComparison.Ordinal))
            {
                findings.Add($"{prefix}package.json must set \"type\": \"module\".");
            }

            var hasScripts = doc.RootElement.TryGetProperty("scripts", out var scripts);
            if (!hasScripts || !scripts.TryGetProperty("lint", out _))
            {
                findings.Add($"{prefix}package.json is missing a 'lint' script.");
            }

            if (!hasScripts || !scripts.TryGetProperty("typecheck", out _))
            {
                findings.Add($"{prefix}package.json is missing a 'typecheck' script.");
            }

            // ts-ci's pnpm setup reads the pnpm version from here; without it the job cannot install.
            var packageManager = doc.RootElement.TryGetProperty("packageManager", out var pm) ? pm.GetString() : null;
            if (packageManager is null || !packageManager.StartsWith("pnpm@", StringComparison.Ordinal))
            {
                findings.Add($"{prefix}package.json must set \"packageManager\": \"pnpm@<version>\".");
            }

            // The shared TypeScript config is pinned to a foundations commit, which must match every other pin.
            foreach (var section in new[] { "dependencies", "devDependencies" })
            {
                if (!doc.RootElement.TryGetProperty(section, out var deps)
                    || (!deps.TryGetProperty("@umbound/foundations-ts", out var spec)
                        && !deps.TryGetProperty("@rtkelly-labs/foundations-ts", out spec)))
                {
                    continue;
                }

                var match = Regex.Match(spec.GetString() ?? string.Empty, @"(?:umbound|rtkelly-labs)/foundations#([0-9a-fA-F]+)");
                if (!match.Success)
                {
                    continue;
                }

                if (IsFullSha(match.Groups[1].Value))
                {
                    observedShas[$"{prefix}package.json"] = match.Groups[1].Value;
                }
                else
                {
                    findings.Add($"{prefix}package.json pins @umbound/foundations-ts to '{match.Groups[1].Value}' instead of a 40-character commit SHA.");
                }
            }
        }
        catch (JsonException ex)
        {
            findings.Add($"Invalid {prefix}package.json: {ex.Message}");
        }
    }

    var tsconfigPath = Path.Combine(tsDirFull, "tsconfig.json");
    if (!File.Exists(tsconfigPath))
    {
        findings.Add($"Missing {prefix}tsconfig.json.");
    }
    else
    {
        var text = File.ReadAllText(tsconfigPath);
        var extendsFoundations = text.Contains("@umbound/foundations-ts", StringComparison.OrdinalIgnoreCase)
            || text.Contains("@rtkelly-labs/foundations-ts", StringComparison.OrdinalIgnoreCase);
        var hasStrict = Regex.IsMatch(text, @"""strict""\s*:\s*true");
        if (!extendsFoundations && !hasStrict)
        {
            findings.Add($"{prefix}tsconfig.json must extend @umbound/foundations-ts or enable \"strict\": true.");
        }
    }

    var hasEslint = File.Exists(Path.Combine(tsDirFull, "eslint.config.mjs"))
        || File.Exists(Path.Combine(tsDirFull, "eslint.config.js"))
        || File.Exists(Path.Combine(tsDirFull, "eslint.config.ts"));
    if (!hasEslint)
    {
        findings.Add($"Missing {prefix}eslint.config.mjs.");
    }

    var hasLsLint = File.Exists(Path.Combine(tsDirFull, ".ls-lint.yml"))
        || File.Exists(Path.Combine(repoDir, ".ls-lint.yml"));
    if (!hasLsLint)
    {
        findings.Add($"Missing .ls-lint.yml (in {prefix} or repository root).");
    }
}

static void CheckWorkflowPins(string repoDir, List<string> findings, Dictionary<string, string> observedShas)
{
    var workflowsDir = Path.Combine(repoDir, ".github", "workflows");
    if (!Directory.Exists(workflowsDir))
    {
        return;
    }

    var workflowFiles = Directory.EnumerateFiles(workflowsDir, "*.yml")
        .Concat(Directory.EnumerateFiles(workflowsDir, "*.yaml"))
        .Order(StringComparer.Ordinal);

    foreach (var file in workflowFiles)
    {
        var text = File.ReadAllText(file);
        var rel = Path.GetRelativePath(repoDir, file);
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        var nonScalarLines = StripBlockScalarLines(lines);

        var matches = Regex.Matches(text, @"uses:\s*(?:umbound|rtkelly-labs)/foundations/\.github/(?:workflows|actions)/[^\s@]+@([^\s#]+)");
        foreach (Match match in matches)
        {
            var refVal = match.Groups[1].Value.Trim();
            if (!IsFullSha(refVal))
            {
                findings.Add($"{rel} references umbound/foundations@{refVal} instead of a 40-character commit SHA.");
            }
            else
            {
                observedShas[rel] = refVal;
            }
        }

        // Every external action or reusable workflow reference (outside block scalars like `run: |`) must pin a full 40-character SHA.
        foreach (var rawLine in nonScalarLines)
        {
            var clean = StripYamlComment(rawLine);
            var externalUses = Regex.Matches(clean, @"(?:^\s*(?:-\s*)?|[{,]\s*)(?:['""]?uses['""]?)\s*:\s*['""]?([A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+)@([^\s#'"",}\]]+)");
            foreach (Match match in externalUses)
            {
                var target = match.Groups[1].Value;
                var refVal = match.Groups[2].Value.Trim();
                if (!IsFullSha(refVal))
                {
                    findings.Add($"{rel} pins '{target}@{refVal}' instead of a 40-character commit SHA.");
                }
            }
        }

        // Top-level permissions must be declared explicitly (least privilege, e.g. `permissions: {}`), plain or quoted.
        if (!nonScalarLines.Any(static l => Regex.IsMatch(StripYamlComment(l), @"^(?:permissions|'permissions'|""permissions"")\s*:")))
        {
            findings.Add($"{rel} is missing a top-level 'permissions:' declaration.");
        }

        // Pull request triggers must scope `branches:` to the default branch so stacked PRs skip CI.
        CheckPullRequestBranchScope(repoDir, rel, nonScalarLines, findings);
    }
}

static List<string> StripBlockScalarLines(string[] lines)
{
    var result = new List<string>(lines.Length);
    int? blockOwnerIndent = null;
    for (var i = 0; i < lines.Length; i++)
    {
        var line = lines[i];
        if (blockOwnerIndent is { } ownerIndent)
        {
            if (string.IsNullOrWhiteSpace(line) || CountLeadingSpaces(line) > ownerIndent)
            {
                continue;
            }

            blockOwnerIndent = null;
        }

        result.Add(line);
        var clean = StripYamlComment(line).TrimEnd();
        if (Regex.IsMatch(clean, @":\s*[|>][+-]?[0-9]*$"))
        {
            blockOwnerIndent = CountLeadingSpaces(line);
        }
    }

    return result;
}

static void CheckPullRequestBranchScope(string repoDir, string rel, IReadOnlyList<string> lines, List<string> findings)
{
    var onIndex = -1;
    for (var i = 0; i < lines.Count; i++)
    {
        if (Regex.IsMatch(StripYamlComment(lines[i]), @"^(?:on|'on'|""on"")\s*:"))
        {
            onIndex = i;
            break;
        }
    }

    if (onIndex < 0)
    {
        return;
    }

    var defaultBranch = ResolveDefaultBranch(repoDir);
    var onLine = StripYamlComment(lines[onIndex]);
    var afterColon = onLine[(onLine.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
    if (afterColon.Length > 0)
    {
        if (!Regex.IsMatch(afterColon, @"\bpull_request\b"))
        {
            return;
        }

        // Handle inline flow mappings such as `on: { pull_request: { branches: [main] } }`.
        var inlinePr = ExtractInlineMapping(afterColon, "pull_request");
        if (inlinePr is null || !InlineMappingRestrictsToDefaultBranch(inlinePr, defaultBranch))
        {
            findings.Add($"{rel} triggers on pull_request without scoping branches to the default branch (stacked PRs would run CI).");
        }

        return;
    }

    var prIndex = -1;
    var prIndent = -1;
    for (var i = onIndex + 1; i < lines.Count; i++)
    {
        var stripped = StripYamlComment(lines[i]);
        if (string.IsNullOrWhiteSpace(stripped))
        {
            continue;
        }

        var indent = CountLeadingSpaces(lines[i]);
        if (indent == 0)
        {
            break;
        }

        if (Regex.IsMatch(stripped.TrimStart(), @"^(?:pull_request|'pull_request'|""pull_request"")\s*:"))
        {
            prIndex = i;
            prIndent = indent;
            break;
        }
    }

    if (prIndex < 0)
    {
        return;
    }

    var prLine = StripYamlComment(lines[prIndex]);
    var afterPrColon = prLine[(prLine.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
    if (afterPrColon.Length > 0)
    {
        if (!InlineMappingRestrictsToDefaultBranch(afterPrColon, defaultBranch))
        {
            findings.Add($"{rel} triggers on pull_request without scoping branches to the default branch (stacked PRs would run CI).");
        }

        return;
    }

    List<string>? branches = null;
    for (var i = prIndex + 1; i < lines.Count; i++)
    {
        var stripped = StripYamlComment(lines[i]);
        if (string.IsNullOrWhiteSpace(stripped))
        {
            continue;
        }

        var indent = CountLeadingSpaces(lines[i]);
        if (indent <= prIndent)
        {
            break;
        }

        var trimmed = stripped.TrimStart();
        if (Regex.IsMatch(trimmed, @"^(?:branches|'branches'|""branches"")\s*:"))
        {
            branches = [];
            var inlineVal = trimmed[(trimmed.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim();
            if (inlineVal.Length > 0)
            {
                branches.AddRange(ParseYamlSequenceItems(inlineVal));
            }
            else
            {
                for (var j = i + 1; j < lines.Count; j++)
                {
                    var itemLine = StripYamlComment(lines[j]);
                    if (string.IsNullOrWhiteSpace(itemLine))
                    {
                        continue;
                    }

                    var itemIndent = CountLeadingSpaces(lines[j]);
                    var itemTrimmed = itemLine.TrimStart();
                    // YAML allows indentless sequence items at the same indentation as the `branches:` key.
                    if (itemIndent < indent || (itemIndent == indent && !itemTrimmed.StartsWith('-', StringComparison.Ordinal)))
                    {
                        break;
                    }

                    if (itemTrimmed.StartsWith('-', StringComparison.Ordinal))
                    {
                        var val = UnquoteYamlScalar(itemTrimmed[1..].Trim());
                        if (val.Length > 0)
                        {
                            branches.Add(val);
                        }
                    }
                }
            }

            break;
        }
    }

    if (branches is null || !AreOnlyDefaultBranch(branches, defaultBranch))
    {
        findings.Add($"{rel} triggers on pull_request without scoping branches to the default branch (stacked PRs would run CI).");
    }
}

static string? ResolveDefaultBranch(string repoDir)
{
    if (!Directory.Exists(Path.Combine(repoDir, ".git")) && !File.Exists(Path.Combine(repoDir, ".git")))
    {
        return null;
    }

    var psi = new ProcessStartInfo("git")
    {
        WorkingDirectory = repoDir,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
    };
    psi.ArgumentList.Add("symbolic-ref");
    psi.ArgumentList.Add("--quiet");
    psi.ArgumentList.Add("--short");
    psi.ArgumentList.Add("refs/remotes/origin/HEAD");

    using var process = Process.Start(psi);
    if (process is null)
    {
        return null;
    }

    var output = process.StandardOutput.ReadToEnd().Trim();
    process.WaitForExit();
    if (process.ExitCode != 0 || output.Length == 0)
    {
        return null;
    }

    const string Prefix = "origin/";
    return output.StartsWith(Prefix, StringComparison.Ordinal) ? output[Prefix.Length..] : output;
}

static bool AreOnlyDefaultBranch(IReadOnlyList<string> branches, string? defaultBranch)
{
    if (branches.Count != 1)
    {
        return false;
    }

    var branch = branches[0];
    if (branch.Contains('*', StringComparison.Ordinal))
    {
        return false;
    }

    return defaultBranch is not null
        ? string.Equals(branch, defaultBranch, StringComparison.Ordinal)
        : branch is "main" or "master";
}

static bool InlineMappingRestrictsToDefaultBranch(string mapping, string? defaultBranch)
{
    var trimmed = mapping.Trim();
    if (!trimmed.StartsWith('{', StringComparison.Ordinal) || !trimmed.EndsWith('}', StringComparison.Ordinal))
    {
        return false;
    }

    var inner = trimmed[1..^1];
    var match = Regex.Match(inner, @"(?:^|[,{\s])(?:branches|'branches'|""branches"")\s*:\s*(\[[^\]]*\]|[^,}]+)");
    if (!match.Success)
    {
        return false;
    }

    var branches = ParseYamlSequenceItems(match.Groups[1].Value.Trim());
    return AreOnlyDefaultBranch(branches, defaultBranch);
}

static string? ExtractInlineMapping(string flowMapping, string key)
{
    var escaped = Regex.Escape(key);
    var match = Regex.Match(flowMapping, $@"(?:^|[,{{\s])(?:{escaped}|'{escaped}'|""{escaped}"")\s*:\s*\{{");
    if (!match.Success)
    {
        return null;
    }

    var start = match.Index + match.Length - 1;
    var depth = 0;
    var inSingle = false;
    var inDouble = false;
    for (var i = start; i < flowMapping.Length; i++)
    {
        var c = flowMapping[i];
        if (c == '\'' && !inDouble)
        {
            inSingle = !inSingle;
        }
        else if (c == '"' && !inSingle)
        {
            inDouble = !inDouble;
        }
        else if (!inSingle && !inDouble)
        {
            if (c == '{')
            {
                depth++;
            }
            else if (c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return flowMapping[start..(i + 1)];
                }
            }
        }
    }

    return null;
}

static List<string> ParseYamlSequenceItems(string value)
{
    var trimmed = value.Trim();
    if (trimmed.StartsWith('[', StringComparison.Ordinal) && trimmed.EndsWith(']', StringComparison.Ordinal))
    {
        var inner = trimmed[1..^1];
        return
        [
            .. inner.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(static s => UnquoteYamlScalar(s.Trim()))
                .Where(static s => s.Length > 0),
        ];
    }

    var scalar = UnquoteYamlScalar(trimmed);
    return scalar.Length > 0 ? [scalar] : [];
}

static string UnquoteYamlScalar(string value)
{
    if (value.Length >= 2 && ((value[0] == '\'' && value[^1] == '\'') || (value[0] == '"' && value[^1] == '"')))
    {
        return value[1..^1].Trim();
    }

    return value;
}

static string StripYamlComment(string line)
{
    var inSingle = false;
    var inDouble = false;
    for (var i = 0; i < line.Length; i++)
    {
        var c = line[i];
        if (c == '\'' && !inDouble)
        {
            inSingle = !inSingle;
        }
        else if (c == '"' && !inSingle)
        {
            inDouble = !inDouble;
        }
        else if (c == '#' && !inSingle && !inDouble && (i == 0 || char.IsWhiteSpace(line[i - 1])))
        {
            return line[..i];
        }
    }

    return line;
}

static int CountLeadingSpaces(string line)
{
    var count = 0;
    while (count < line.Length && line[count] == ' ')
    {
        count++;
    }

    return count;
}

static void CheckGitPins(string repoDir, List<string> findings)
{
    var manifestPath = Path.Combine(repoDir, "git-pins.json");
    if (!File.Exists(manifestPath))
    {
        return;
    }

    JsonDocument doc;
    try
    {
        doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
    }
    catch (JsonException ex)
    {
        findings.Add($"Invalid git-pins.json: {ex.Message}");
        return;
    }

    using (doc)
    {
        if (!doc.RootElement.TryGetProperty("pins", out var pins) || pins.ValueKind != JsonValueKind.Array)
        {
            findings.Add("git-pins.json must contain a top-level 'pins' array.");
            return;
        }

        if (pins.GetArrayLength() == 0)
        {
            findings.Add("git-pins.json 'pins' array must not be empty.");
            return;
        }

        var seenDests = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fullRepoRoot = Path.GetFullPath(repoDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var index = 0;

        foreach (var pin in pins.EnumerateArray())
        {
            index++;
            if (pin.ValueKind != JsonValueKind.Object)
            {
                findings.Add($"git-pins.json pins[{index - 1}] must be an object.");
                continue;
            }

            var repo = pin.TryGetProperty("repo", out var repoEl) && repoEl.ValueKind == JsonValueKind.String
                ? repoEl.GetString()?.Trim()
                : null;
            var sha = pin.TryGetProperty("sha", out var shaEl) && shaEl.ValueKind == JsonValueKind.String
                ? shaEl.GetString()?.Trim()
                : null;
            var dest = pin.TryGetProperty("dest", out var destEl) && destEl.ValueKind == JsonValueKind.String
                ? destEl.GetString()?.Trim()
                : null;

            var label = !string.IsNullOrEmpty(dest) ? dest : $"pins[{index - 1}]";

            if (string.IsNullOrEmpty(repo))
            {
                findings.Add($"git-pins.json pin '{label}' is missing a 'repo' URL.");
            }

            if (string.IsNullOrEmpty(sha) || !IsFullSha(sha))
            {
                findings.Add($"git-pins.json pin '{label}' sha '{sha ?? string.Empty}' must be a full 40-character commit SHA (branches and tags are not allowed).");
            }

            if (string.IsNullOrEmpty(dest))
            {
                findings.Add($"git-pins.json pin '{label}' is missing a 'dest' path.");
                continue;
            }

            if (Path.IsPathRooted(dest))
            {
                findings.Add($"git-pins.json pin '{dest}' must use a relative destination path.");
                continue;
            }

            var normalizedDest = dest.Replace('\\', '/').Trim('/');
            if (normalizedDest.Length == 0 || normalizedDest.Split('/').Any(static s => s is "." or ".."))
            {
                findings.Add($"git-pins.json pin '{dest}' has an invalid destination path.");
                continue;
            }

            var fullDest = Path.GetFullPath(Path.Combine(repoDir, normalizedDest));
            if (!fullDest.StartsWith(fullRepoRoot, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add($"git-pins.json pin '{dest}' escapes the repository root.");
                continue;
            }

            if (!seenDests.Add(normalizedDest))
            {
                findings.Add($"git-pins.json has duplicate destination path '{normalizedDest}'.");
            }

            if (!IsPathGitIgnored(repoDir, normalizedDest))
            {
                findings.Add($"git-pins.json pin destination '{normalizedDest}' must be ignored by .gitignore.");
            }
        }
    }
}

static bool IsPathGitIgnored(string repoDir, string relativePath)
{
    if (Directory.Exists(Path.Combine(repoDir, ".git")) || File.Exists(Path.Combine(repoDir, ".git")))
    {
        foreach (var candidate in new[] { relativePath, $"{relativePath}/" })
        {
            var psi = new ProcessStartInfo("git")
            {
                WorkingDirectory = repoDir,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            psi.ArgumentList.Add("check-ignore");
            psi.ArgumentList.Add("-q");
            psi.ArgumentList.Add("--no-index");
            psi.ArgumentList.Add("--");
            psi.ArgumentList.Add(candidate);

            using var process = Process.Start(psi);
            if (process is not null)
            {
                process.WaitForExit();
                if (process.ExitCode == 0)
                {
                    return true;
                }
            }
        }

        return false;
    }

    var gitignorePath = Path.Combine(repoDir, ".gitignore");
    if (!File.Exists(gitignorePath))
    {
        return false;
    }

    var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    var parts = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
    for (var i = 0; i < parts.Length; i++)
    {
        _ = prefixes.Add(string.Join('/', parts[..(i + 1)]));
    }

    var ignored = false;
    foreach (var raw in File.ReadAllLines(gitignorePath))
    {
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith('#', StringComparison.Ordinal))
        {
            continue;
        }

        var negated = line.StartsWith('!', StringComparison.Ordinal);
        if (negated)
        {
            line = line[1..].Trim();
        }

        var pattern = line.TrimStart('/');
        if (pattern.EndsWith("/**", StringComparison.Ordinal))
        {
            pattern = pattern[..^3];
        }
        else if (pattern.EndsWith("/*", StringComparison.Ordinal))
        {
            pattern = pattern[..^2];
        }

        pattern = pattern.TrimEnd('/');
        if (prefixes.Contains(pattern))
        {
            ignored = !negated;
        }
    }

    return ignored;
}

static bool IsFullSha(string value) =>
    value.Length == 40 && value.All(static c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));
