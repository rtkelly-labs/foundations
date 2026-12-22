#:property PublishAot=false
// Mutation testing with Stryker.NET, in parts small enough to finish: the changed lines of a pull request, or a few
// areas of the code each week. Coverage says a line ran; a killed mutant says a test noticed it change.
//
// Usage:
//   dotnet run <path>/mutation.cs -- plan --config mutation.json --mode changed --base <commit> [--out plan.json]
//   dotnet run <path>/mutation.cs -- plan --config mutation.json --mode rotate [--count 1] [--turn <n>]
//   dotnet run <path>/mutation.cs -- plan --config mutation.json --mode all | --mode area --area <project>/<area>
//   dotnet run <path>/mutation.cs -- report --plan plan.json --reports <dir> [--out <dir>] [--scope <name>] [--github]
//
// mutation.json names the projects and splits each into areas. Files no area names form the area `rest`, so a new
// folder is mutated before anyone lists it. Globs are relative to the project's folder:
//   { "projects": [ { "name": "core", "project": "src/App/App.csproj", "tests": "tests/App.Tests",
//                     "exclude": ["Migrations/**"], "areas": { "parsing": ["Parsing/**/*.cs"] } } ] }
//
// `plan` writes one entry per Stryker run: { id, tests, project, mutate: [...] }. `report` reads each run's
// <dir>/<id>/reports/mutation-report.json and writes report.md, survivors.json and one Diffra metrics payload per entry.
// Rules:
//   - a planned run without a report fails, so a timeout or a crash is never read as a result;
//   - an area whose run tested no mutant fails: its globs match nothing, or Stryker is broken;
//   - a mutant inside the changed lines that Stryker filtered out fails, for the same reason;
//   - survivors never fail: they are for a person to read.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

const string Usage = "usage: mutation.cs plan --config PATH --mode changed|rotate|all|area [--base COMMIT] [--area NAME] [--count N] [--turn N] [--out PATH]\n"
    + "       mutation.cs report --plan PATH --reports DIR [--out DIR] [--scope NAME] [--github]";
const string RestArea = "rest";
const int ListedSurvivors = 50;
const int AnnotatedSurvivors = 10;

if (args.Length == 0)
{
    Console.Error.WriteLine(Usage);
    return 2;
}

var options = new Dictionary<string, string>(StringComparer.Ordinal);
for (var i = 1; i < args.Length; i++)
{
    if (args[i] == "--github")
    {
        options[args[i]] = "true";
    }
    else if (args[i].StartsWith("--", StringComparison.Ordinal) && i + 1 < args.Length)
    {
        options[args[i]] = args[++i];
    }
    else
    {
        Console.Error.WriteLine(Usage);
        return 2;
    }
}

try
{
    return args[0] switch
    {
        "plan" => Plan(options),
        "report" => Report(options),
        _ => throw new InvalidDataException(Usage),
    };
}
catch (Exception error) when (error is InvalidDataException or IOException or JsonException or KeyNotFoundException)
{
    Console.WriteLine($"::error title=Mutation testing::{Escape(error.Message)}");
    return 1;
}

static int Plan(Dictionary<string, string> options)
{
    var projects = ReadProjects(Required(options, "--config"));
    var areas = projects.SelectMany(AreaEntries).OrderBy(entry => entry.Id, StringComparer.Ordinal).ToArray();
    var mode = Required(options, "--mode");
    Entry[] entries;
    switch (mode)
    {
        case "changed":
            entries = [.. projects.Select(project => ChangedEntry(project, ChangedLines(Required(options, "--base")))).OfType<Entry>()];
            break;
        case "all":
            entries = areas;
            break;
        case "area":
            var name = Required(options, "--area");
            entries = [.. areas.Where(entry => entry.Name == name)];
            if (entries.Length == 0)
            {
                throw new InvalidDataException($"No area '{name}'. The areas are {string.Join(", ", areas.Select(entry => entry.Name))}.");
            }

            break;
        case "rotate":
            // The turn is the week, so every area gets one without any state to keep.
            var count = Math.Clamp(Number(options, "--count", 1), 1, areas.Length);
            var turn = Number(options, "--turn", (int)((DateTimeOffset.UtcNow - DateTimeOffset.UnixEpoch).TotalDays / 7));
            entries = [.. Enumerable.Range(0, count).Select(offset => areas[(int)((((long)turn * count) + offset) % areas.Length)])];
            break;
        default:
            throw new InvalidDataException($"Unknown mode '{mode}'.");
    }

    var json = WriteJson(writer =>
    {
        writer.WriteStartArray();
        foreach (var entry in entries)
        {
            writer.WriteStartObject();
            writer.WriteString("id", entry.Id);
            writer.WriteString("name", entry.Name);
            writer.WriteString("project", entry.Project);
            writer.WriteString("tests", entry.Tests);
            writer.WriteStartArray("mutate");
            foreach (var glob in entry.Mutate)
            {
                writer.WriteStringValue(glob);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("lines");
            foreach (var range in entry.Lines)
            {
                writer.WriteStartObject();
                writer.WriteString("file", range.File);
                writer.WriteNumber("first", range.First);
                writer.WriteNumber("last", range.Last);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }, indented: false);
    if (options.TryGetValue("--out", out var path))
    {
        File.WriteAllText(path, json);
    }

    Console.WriteLine(json);
    return 0;
}

static int Report(Dictionary<string, string> options)
{
    using var plan = JsonDocument.Parse(File.ReadAllText(Required(options, "--plan")));
    var reports = Required(options, "--reports");
    var output = options.GetValueOrDefault("--out");
    var scope = options.GetValueOrDefault("--scope", "mutation");
    var problems = new List<string>();
    var results = new List<Result>();
    foreach (var element in plan.RootElement.EnumerateArray())
    {
        var id = Text(element, "id");
        var name = Text(element, "name");
        LineRange[] lines = [.. element.GetProperty("lines").EnumerateArray()
            .Select(range => new LineRange(Text(range, "file"), range.GetProperty("first").GetInt32(), range.GetProperty("last").GetInt32()))];
        var path = Path.Combine(reports, id, "reports", "mutation-report.json");
        if (!File.Exists(path))
        {
            problems.Add($"{name}: no report. Its run failed, timed out or was cancelled.");
            continue;
        }

        var result = ReadReport(name, id, path, Path.GetDirectoryName(Text(element, "project")) ?? string.Empty, lines);
        if (lines.Length == 0 && result.Valid == 0)
        {
            problems.Add($"{name}: no mutant was tested. Its globs match nothing, or Stryker could not compile the mutants.");
        }
        else if (result.Missed > 0)
        {
            problems.Add($"{name}: Stryker filtered out {result.Missed} mutant(s) inside the changed lines, so the result is incomplete.");
        }

        results.Add(result);
    }

    var markdown = Markdown(results, problems, plan.RootElement.GetArrayLength());
    Console.WriteLine(markdown);
    if (output is not null)
    {
        _ = Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "report.md"), markdown);
        File.WriteAllText(Path.Combine(output, "survivors.json"), Survivors(results));
        foreach (var result in results.Where(result => result.Valid > 0))
        {
            File.WriteAllText(Path.Combine(output, $"payload-{result.Id}.json"), Payload(scope, result));
        }
    }

    if (options.ContainsKey("--github"))
    {
        foreach (var mutant in results.SelectMany(result => result.Survivors).Take(AnnotatedSurvivors))
        {
            Console.WriteLine($"::notice file={mutant.File},line={mutant.Line},title=Surviving mutant::{Escape(Describe(mutant))}");
        }
    }

    foreach (var problem in problems)
    {
        Console.WriteLine($"::error title=Incomplete mutation report::{Escape(problem)}");
    }

    return problems.Count == 0 ? 0 : 1;
}

static Result ReadReport(string name, string id, string path, string folder, LineRange[] lines)
{
    using var report = JsonDocument.Parse(File.ReadAllText(path));
    int killed = 0, timedOut = 0, survived = 0, notReached = 0, missed = 0;
    var survivors = new List<Mutant>();
    foreach (var file in report.RootElement.GetProperty("files").EnumerateObject())
    {
        var source = RepositoryPath(file.Name, folder);
        foreach (var element in file.Value.GetProperty("mutants").EnumerateArray())
        {
            var location = element.GetProperty("location");
            var first = location.GetProperty("start").GetProperty("line").GetInt32();
            var last = location.GetProperty("end").GetProperty("line").GetInt32();
            var mutant = new Mutant(source, first, Text(element, "mutatorName"), Text(element, "replacement"), Text(element, "status"));
            switch (mutant.Status)
            {
                case "Killed":
                    killed++;
                    break;
                case "Timeout":
                    timedOut++;
                    break;
                case "Survived":
                    survived++;
                    survivors.Add(mutant);
                    break;
                case "NoCoverage":
                    notReached++;
                    survivors.Add(mutant);
                    break;
                // The reason Stryker gives every mutant outside `--mutate`. Any other ignored mutant was meant to be.
                case "Ignored" when Text(element, "statusReason").Contains("mutate filter", StringComparison.OrdinalIgnoreCase)
                    && lines.Any(range => range.File == source && range.First <= first && last <= range.Last):
                    missed++;
                    break;
                default:
                    break;
            }
        }
    }

    return new Result(name, id, killed, timedOut, survived, notReached, missed,
        [.. survivors.OrderBy(mutant => mutant.File, StringComparer.Ordinal).ThenBy(mutant => mutant.Line)]);
}

static string Markdown(List<Result> results, List<string> problems, int planned)
{
    var text = new StringBuilder("## Mutation testing\n\n");
    if (problems.Count > 0)
    {
        _ = text.Append("**Incomplete.** ").AppendJoin(' ', problems).Append("\n\n");
    }

    if (planned == 0)
    {
        return text.Append("No mutable C# changed, so there was nothing to test.\n").ToString();
    }

    if (results.Count > 0)
    {
        // `Gap` is reach minus score: code the tests run without checking what it did.
        _ = text.Append("| Area | Score | Reached | Gap | Killed | Timed out | Survived | Not reached |\n")
            .Append("| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |\n");
        foreach (var result in results)
        {
            _ = result.Valid == 0
                ? text.Append(CultureInfo.InvariantCulture, $"| {result.Name} | no mutants | | | 0 | 0 | 0 | 0 |\n")
                : text.Append(CultureInfo.InvariantCulture, $"| {result.Name} | {result.Score:F1}% | {result.Reached:F1}% | {result.Reached - result.Score:F1} | {result.Killed} | {result.TimedOut} | {result.Survived} | {result.NotReached} |\n");
        }
    }

    // Cheapest first: code no test reaches, then whole blocks that can go unnoticed, then single changes.
    AppendGroup(text, "No test reaches these lines. Test them, or delete them", [.. results.SelectMany(result => result.Survivors).Where(mutant => mutant.Status == "NoCoverage")]);
    Mutant[] survived = [.. results.SelectMany(result => result.Survivors).Where(mutant => mutant.Status != "NoCoverage")];
    AppendGroup(text, "These whole blocks can be removed and every test still passes", [.. survived.Where(IsBlock)]);
    AppendGroup(text, "Tests run these lines and pass whichever way they go. Assert on the result, or decide it does not matter", [.. survived.Where(mutant => !IsBlock(mutant))]);
    return text.ToString();
}

static bool IsBlock(Mutant mutant) => mutant.Mutator.StartsWith("Block removal", StringComparison.Ordinal);

static void AppendGroup(StringBuilder text, string title, Mutant[] mutants)
{
    if (mutants.Length == 0)
    {
        return;
    }

    _ = text.Append(CultureInfo.InvariantCulture, $"\n### {title} ({mutants.Length})\n\n");
    foreach (var mutant in mutants.Take(ListedSurvivors))
    {
        _ = text.Append(CultureInfo.InvariantCulture, $"- `{mutant.File}:{mutant.Line}` {Describe(mutant)}\n");
    }

    if (mutants.Length > ListedSurvivors)
    {
        _ = text.Append(CultureInfo.InvariantCulture, $"\n{mutants.Length - ListedSurvivors} more are in survivors.json.\n");
    }
}

static string Describe(Mutant mutant)
{
    var replacement = string.Join(' ', mutant.Replacement.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    var shown = replacement.Length > 80 ? replacement[..80] + "…" : replacement;
    return shown.Length == 0 ? mutant.Mutator : $"{mutant.Mutator}: `{shown.Replace('`', '\'')}`";
}

static string Survivors(List<Result> results) => WriteJson(writer =>
{
    writer.WriteStartArray();
    foreach (var result in results)
    {
        foreach (var mutant in result.Survivors)
        {
            writer.WriteStartObject();
            writer.WriteString("area", result.Name);
            writer.WriteString("file", mutant.File);
            writer.WriteNumber("line", mutant.Line);
            writer.WriteString("mutator", mutant.Mutator);
            writer.WriteString("replacement", mutant.Replacement);
            writer.WriteString("status", mutant.Status);
            writer.WriteEndObject();
        }
    }

    writer.WriteEndArray();
}, indented: true);

// Diffra judges an increase as a regression, so both measures count what the tests let through, in basis points.
static string Payload(string scope, Result result) => WriteJson(writer =>
{
    writer.WriteStartObject();
    writer.WriteString("scope", $"{scope}/{result.Name}");
    writer.WriteString("methodology", "stryker-mutation-v1");
    writer.WriteStartObject("metrics");
    Metric("undetected", 100 - result.Score);
    Metric("notReached", 100 - result.Reached);
    writer.WriteEndObject();
    writer.WriteEndObject();

    void Metric(string name, double percent)
    {
        writer.WriteStartObject(name);
        writer.WriteString("value", Math.Round(percent * 100).ToString(CultureInfo.InvariantCulture));
        writer.WriteString("unit", "basis-points");
        writer.WriteEndObject();
    }
}, indented: true);

static Project[] ReadProjects(string path)
{
    using var document = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
    Project[] projects = [.. document.RootElement.GetProperty("projects").EnumerateArray().Select(element => new Project(
        Text(element, "name"),
        Text(element, "project"),
        Text(element, "tests"),
        Strings(element, "exclude"),
        element.TryGetProperty("areas", out var areas)
            ? [.. areas.EnumerateObject().Select(area => new Area(area.Name, [.. area.Value.EnumerateArray().Select(glob => glob.GetString() ?? string.Empty)]))]
            : []))];
    foreach (var project in projects)
    {
        if (!File.Exists(project.Path) || !Directory.Exists(project.Tests))
        {
            throw new InvalidDataException($"{path}: project '{project.Name}' names a missing project ({project.Path}) or test folder ({project.Tests}).");
        }

        if (project.Areas.Any(area => area.Name == RestArea || area.Globs.Length == 0))
        {
            throw new InvalidDataException($"{path}: project '{project.Name}' has an area with no globs or named '{RestArea}', which is what no other area names.");
        }
    }

    var repeated = projects.SelectMany(AreaEntries).GroupBy(entry => entry.Id, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1);
    return projects.Length == 0 || repeated is not null
        ? throw new InvalidDataException($"{path}: {(repeated is null ? "no projects" : $"two areas share the id '{repeated.Key}'")}.")
        : projects;
}

static IEnumerable<Entry> AreaEntries(Project project)
{
    string[] excluded = [.. project.Exclude.Select(glob => "!" + glob)];
    foreach (var area in project.Areas)
    {
        yield return new Entry(Id($"{project.Name}-{area.Name}"), $"{project.Name}/{area.Name}", project.Path, project.Tests, [.. area.Globs, .. excluded], []);
    }

    yield return new Entry(Id($"{project.Name}-{RestArea}"), $"{project.Name}/{RestArea}", project.Path, project.Tests,
        ["**/*.cs", .. project.Areas.SelectMany(area => area.Globs).Select(glob => "!" + glob), .. excluded], []);
}

static Entry? ChangedEntry(Project project, LineRange[] changed)
{
    var folder = Path.GetDirectoryName(project.Path)?.Replace('\\', '/') ?? string.Empty;
    LineRange[] lines = [.. changed.Where(range => folder.Length == 0 || range.File.StartsWith(folder + "/", StringComparison.Ordinal))];
    if (lines.Length == 0)
    {
        return null;
    }

    var mutate = lines.GroupBy(range => range.File, StringComparer.Ordinal)
        .Select(file => file.Key[(folder.Length == 0 ? 0 : folder.Length + 1)..] + CharacterSpans(File.ReadAllText(file.Key), file));
    return new Entry(Id($"{project.Name}-changed"), $"{project.Name}/changed", project.Path, project.Tests,
        [.. mutate, .. project.Exclude.Select(glob => "!" + glob)], lines);
}

// Stryker's `{a..b}` suffix counts characters from the start of the file, not lines.
static string CharacterSpans(string text, IEnumerable<LineRange> ranges)
{
    var starts = new List<int> { 0 };
    for (var i = 0; i < text.Length; i++)
    {
        if (text[i] == '\n')
        {
            starts.Add(i + 1);
        }
    }

    starts.Add(text.Length);
    return string.Concat(ranges.Select(range => string.Create(CultureInfo.InvariantCulture,
        $"{{{starts[Math.Min(range.First - 1, starts.Count - 1)]}..{starts[Math.Min(range.Last, starts.Count - 1)]}}}")));
}

static LineRange[] ChangedLines(string baseCommit)
{
    var start = new ProcessStartInfo("git") { RedirectStandardOutput = true };
    foreach (var argument in (string[])["-c", "core.quotePath=false", "diff", "--no-color", "--no-ext-diff", "--unified=0", "--diff-filter=AMR", "--relative", $"{baseCommit}...HEAD", "--", "*.cs"])
    {
        start.ArgumentList.Add(argument);
    }

    using var git = Process.Start(start) ?? throw new InvalidDataException("git did not start.");
    var diff = git.StandardOutput.ReadToEnd();
    git.WaitForExit();
    if (git.ExitCode != 0)
    {
        throw new InvalidDataException($"git diff against {baseCommit} failed with exit code {git.ExitCode}. Check out enough history to reach it.");
    }

    var ranges = new List<LineRange>();
    var file = string.Empty;
    var header = false;
    foreach (var line in diff.Split('\n'))
    {
        if (line.StartsWith("diff --git ", StringComparison.Ordinal))
        {
            header = true;
        }
        else if (header && line.StartsWith("+++ b/", StringComparison.Ordinal))
        {
            file = line["+++ b/".Length..].TrimEnd('\t', '\r');
        }
        else if (line.StartsWith("@@ ", StringComparison.Ordinal))
        {
            header = false;
            var added = line.Split(' ')[2][1..].Split(',');
            var first = int.Parse(added[0], CultureInfo.InvariantCulture);
            var length = added.Length > 1 ? int.Parse(added[1], CultureInfo.InvariantCulture) : 1;
            if (length > 0)
            {
                ranges.Add(new LineRange(file, first, first + length - 1));
            }
        }
    }

    return [.. ranges];
}

// Stryker keys files by a path relative to the project, or by an absolute one.
static string RepositoryPath(string file, string folder)
{
    var full = Path.IsPathRooted(file) ? file : Path.Combine(Environment.CurrentDirectory, folder, file);
    return Path.GetRelativePath(Environment.CurrentDirectory, full).Replace('\\', '/');
}

static string WriteJson(Action<Utf8JsonWriter> write, bool indented)
{
    using var stream = new MemoryStream();
    using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = indented, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
    {
        write(writer);
    }

    return Encoding.UTF8.GetString(stream.ToArray());
}

static string Id(string name) => string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '-'));

static string Required(Dictionary<string, string> options, string name) =>
    options.TryGetValue(name, out var value) && value.Length > 0 ? value : throw new InvalidDataException($"{name} is required.");

static int Number(Dictionary<string, string> options, string name, int fallback) =>
    !options.TryGetValue(name, out var value) ? fallback
    : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number
    : throw new InvalidDataException($"{name} takes a whole number, not '{value}'.");

static string Text(JsonElement element, string name) =>
    element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;

static string[] Strings(JsonElement element, string name) =>
    element.TryGetProperty(name, out var value) ? [.. value.EnumerateArray().Select(item => item.GetString() ?? string.Empty)] : [];

static string Escape(string text) => text.Replace("%", "%25", StringComparison.Ordinal).Replace("\r", "%0D", StringComparison.Ordinal).Replace("\n", "%0A", StringComparison.Ordinal);

internal sealed record Area(string Name, string[] Globs);

internal sealed record Project(string Name, string Path, string Tests, string[] Exclude, Area[] Areas);

internal sealed record LineRange(string File, int First, int Last);

internal sealed record Entry(string Id, string Name, string Project, string Tests, string[] Mutate, LineRange[] Lines);

internal sealed record Mutant(string File, int Line, string Mutator, string Replacement, string Status);

internal sealed record Result(string Name, string Id, int Killed, int TimedOut, int Survived, int NotReached, int Missed, Mutant[] Survivors)
{
    public int Valid => Killed + TimedOut + Survived + NotReached;

    public double Score => Valid == 0 ? 0 : 100.0 * (Killed + TimedOut) / Valid;

    public double Reached => Valid == 0 ? 0 : 100.0 * (Valid - NotReached) / Valid;
}
