#:property PublishAot=false
// Conformance checker for repositories adopting rtkelly-labs/foundations.
//
// Usage:
//   dotnet run <path>/check-conformance.cs -- [--repo <dir>] [--expected-sha <40-hex>] [--base-packages <path>]
//       [--require-answers] [--stack dotnet|ts-ui|fullstack] [--ts-dir <rel>]
//
// Verifies that a consuming repository remains aligned with its declared Copier answers, pinned foundations commit,
// required Paket tooling (.NET), base-packages.json policy, solution format (.slnx), shared imports, and TS UI baseline.

using System.Text.Json;
using System.Text.RegularExpressions;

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
var answersPath = Path.Combine(repoDir, ".copier-answers.yml");
var answers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

if (File.Exists(answersPath))
{
    foreach (var rawLine in File.ReadAllLines(answersPath))
    {
        var line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith('#'))
        {
            continue;
        }

        var colon = line.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            continue;
        }

        var key = line[..colon].Trim();
        var value = line[(colon + 1)..].Trim().Trim('\'', '"');
        answers[key] = value;
    }
}
else if (requireAnswers)
{
    findings.Add("Missing .copier-answers.yml at repository root.");
}

var hasDotnetFiles = File.Exists(Path.Combine(repoDir, "Directory.Build.props"))
    || File.Exists(Path.Combine(repoDir, "global.json"))
    || Directory.EnumerateFiles(repoDir, "*.slnx", SearchOption.TopDirectoryOnly).Any()
    || Directory.EnumerateFiles(repoDir, "*.sln", SearchOption.TopDirectoryOnly).Any();

var tsDirRelative = explicitTsDir
    ?? (answers.TryGetValue("ts_dir", out var configuredTsDir) && configuredTsDir.Length > 0 ? configuredTsDir : null)
    ?? (File.Exists(Path.Combine(repoDir, "frontend", "package.json")) ? "frontend" : ".");

var tsDirFull = Path.GetFullPath(Path.Combine(repoDir, tsDirRelative));
var hasTsFiles = File.Exists(Path.Combine(tsDirFull, "tsconfig.json"));

var stack = explicitStack
    ?? (answers.TryGetValue("stack", out var declaredStack) && declaredStack.Length > 0 ? declaredStack : null)
    ?? (hasDotnetFiles && hasTsFiles ? "fullstack" : hasDotnetFiles ? "dotnet" : hasTsFiles ? "ts-ui" : "unknown");

if (stack == "unknown")
{
    findings.Add("Could not detect stack (.NET or TypeScript). Pass --stack or add .copier-answers.yml.");
}

var checkDotnet = stack is "dotnet" or "fullstack";
var checkTs = stack is "ts-ui" or "fullstack";

var observedShas = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

if (answers.TryGetValue("foundations_sha", out var answersSha) && answersSha.Length > 0)
{
    if (!IsFullSha(answersSha))
    {
        findings.Add($".copier-answers.yml foundations_sha '{answersSha}' is not a 40-character commit SHA.");
    }
    else
    {
        observedShas[".copier-answers.yml"] = answersSha;
    }
}

if (checkDotnet)
{
    var basePackagesPath = ResolveBasePackagesPath(repoDir, explicitBasePackages);
    CheckDotnetConformance(repoDir, answers, basePackagesPath, findings, notes, observedShas);
}

if (checkTs)
{
    CheckTsConformance(repoDir, tsDirFull, tsDirRelative, findings, observedShas);
}

CheckWorkflowPins(repoDir, findings, observedShas);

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

    var vendored = Path.Combine(repoDir, "paket-files", "build", "rtkelly-labs", "foundations", "dotnet", "base-packages.json");
    if (File.Exists(vendored))
    {
        return vendored;
    }

    return null;
}

static void CheckDotnetConformance(
    string repoDir,
    Dictionary<string, string> answers,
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
        var shaMatches = Regex.Matches(
            depsText,
            @"github\s+rtkelly-labs/foundations:([0-9a-fA-F]{40})\s+dotnet/",
            RegexOptions.Multiline);

        if (shaMatches.Count == 0)
        {
            findings.Add("paket.dependencies does not pin rtkelly-labs/foundations:<40-char-sha> under group Build.");
        }
        else
        {
            var paketShas = shaMatches.Select(m => m.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paketShas.Count > 1)
            {
                findings.Add($"paket.dependencies pins multiple foundations SHAs: {string.Join(", ", paketShas.Select(s => s[..7]))}.");
            }
            else
            {
                observedShas["paket.dependencies"] = paketShas[0];
            }
        }

        if (basePackagesPath is not null)
        {
            CheckPaketBasePackages(depsText, basePackagesPath, answers, findings, notes);
        }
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
    Dictionary<string, string> answers,
    List<string> findings,
    List<string> notes)
{
    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var packages = new Dictionary<string, (string Op, string Version, bool LowestMatchingFalse, string RawLine)>(StringComparer.OrdinalIgnoreCase);

    foreach (var raw in depsText.Split('\n'))
    {
        var line = raw.Trim();
        if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith('#'))
        {
            continue;
        }

        // Stop at the first named group; base packages live in the Main group (Option B).
        if (Regex.IsMatch(line, @"^group\s+\S+", RegexOptions.IgnoreCase))
        {
            break;
        }

        var headerMatch = Regex.Match(line, @"^(storage|strategy|lowest_matching|framework)\s*:\s*(\S+)$", RegexOptions.IgnoreCase);
        if (headerMatch.Success)
        {
            headers[headerMatch.Groups[1].Value] = headerMatch.Groups[2].Value;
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

    var archetype = answers.TryGetValue("dotnet_archetype", out var a) && a.Length > 0 ? a : "library";

    if (root.TryGetProperty("packages", out var basePackages))
    {
        foreach (var pkg in basePackages.EnumerateArray())
        {
            var id = pkg.GetProperty("id").GetString() ?? string.Empty;
            var mode = pkg.GetProperty("mode").GetString() ?? "pinned";
            var baselineVerStr = pkg.GetProperty("version").GetString() ?? string.Empty;
            var scope = pkg.TryGetProperty("scope", out var s) ? s.GetString() ?? "all" : "all";

            var applies = string.Equals(scope, "all", StringComparison.OrdinalIgnoreCase)
                || string.Equals(scope, archetype, StringComparison.OrdinalIgnoreCase);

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
                    || !deps.TryGetProperty("@rtkelly-labs/foundations-ts", out var spec))
                {
                    continue;
                }

                var match = Regex.Match(spec.GetString() ?? string.Empty, @"rtkelly-labs/foundations#([0-9a-fA-F]+)");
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
                    findings.Add($"{prefix}package.json pins @rtkelly-labs/foundations-ts to '{match.Groups[1].Value}' instead of a 40-character commit SHA.");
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
        var extendsFoundations = text.Contains("@rtkelly-labs/foundations-ts", StringComparison.OrdinalIgnoreCase);
        var hasStrict = Regex.IsMatch(text, @"""strict""\s*:\s*true");
        if (!extendsFoundations && !hasStrict)
        {
            findings.Add($"{prefix}tsconfig.json must extend @rtkelly-labs/foundations-ts or enable \"strict\": true.");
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

    foreach (var file in Directory.EnumerateFiles(workflowsDir, "*.yml"))
    {
        var text = File.ReadAllText(file);
        var rel = Path.GetRelativePath(repoDir, file);
        var matches = Regex.Matches(text, @"uses:\s*rtkelly-labs/foundations/\.github/workflows/[^\s@]+@([^\s#]+)");
        foreach (Match match in matches)
        {
            var refVal = match.Groups[1].Value.Trim();
            if (!IsFullSha(refVal))
            {
                findings.Add($"{rel} references rtkelly-labs/foundations@{refVal} instead of a 40-character commit SHA.");
            }
            else
            {
                observedShas[rel] = refVal;
            }
        }
    }
}

static bool IsFullSha(string value) =>
    value.Length == 40 && value.All(static c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F'));
