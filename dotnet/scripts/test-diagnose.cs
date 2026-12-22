#:property PublishAot=false
// Finds tests whose result depends on where, when or in what order they run, and the ones that take the time.
//
// Usage:
//   dotnet run <path>/test-diagnose.cs -- <tests.dll>... [--only name,name] [--slowest 20] [--out <dir>]
//
// Runs each built xUnit v3 project, through its own command line, once as it is, then once under each condition:
//   order-a, order-b     a different random order
//   zone-east, zone-west Asia/Kolkata (a half-hour offset) and America/Los_Angeles (behind UTC, with daylight saving)
//   turkish              tr-TR, where "I".ToLower() is not "i" and a decimal point is a comma
//   load                 every core kept busy, so a wall-clock limit that is too tight fails
//   year-end, leap-day   the clock moved, on a machine with `faketime` installed; left out, and said so, without it
// A test that fails in every run is broken, not diagnosed here. A test whose result differs between runs is listed with
// the conditions that changed it, and makes the exit code 1. A dependence on order or load can take more than one try
// to show, so a clean result is evidence and not proof.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml.Linq;

const string Usage = "usage: test-diagnose.cs <tests.dll>... [--only NAME,NAME] [--slowest N] [--out DIR]";
var assemblies = new List<string>();
string[]? only = null;
var slowest = 20;
var output = Path.Combine(Path.GetTempPath(), $"test-diagnose-{Environment.ProcessId}");
for (var i = 0; i < args.Length; i++)
{
    if (args[i] is "--only" or "--slowest" or "--out" && i + 1 < args.Length)
    {
        var value = args[++i];
        switch (args[i - 1])
        {
            case "--only": only = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries); break;
            case "--slowest": slowest = int.Parse(value, CultureInfo.InvariantCulture); break;
            default: output = value; break;
        }
    }
    else
    {
        assemblies.Add(args[i]);
    }
}

if (assemblies.Count == 0 || assemblies.Any(path => path is ['-', ..] || !File.Exists(path)))
{
    Console.Error.WriteLine($"{Usage}\nName test assemblies that are already built.");
    return 2;
}

var faketime = FindOnPath("faketime");
Condition[] conditions =
[
    new("order-a", [":1"], [], null, false),
    new("order-b", [":20011"], [], null, false),
    new("zone-east", [], [new("TZ", "Asia/Kolkata")], null, false),
    new("zone-west", [], [new("TZ", "America/Los_Angeles")], null, false),
    new("turkish", [], [new("LC_ALL", "tr_TR.UTF-8"), new("LANG", "tr_TR.UTF-8")], null, false),
    new("load", [], [], null, true),
    new("year-end", [], [], "2027-12-31 23:59:30", false),
    new("leap-day", [], [], "2028-02-29 12:00:00", false),
];
if (only?.Except(conditions.Select(condition => condition.Name), StringComparer.Ordinal).FirstOrDefault() is { } unknown)
{
    Console.Error.WriteLine($"No condition '{unknown}'. They are {string.Join(", ", conditions.Select(condition => condition.Name))}.");
    return 2;
}

_ = Directory.CreateDirectory(output);
var report = new StringBuilder("## Test diagnosis\n");
var unstable = 0;
foreach (var assembly in assemblies.Select(Path.GetFullPath))
{
    var name = Path.GetFileNameWithoutExtension(assembly);
    var baseline = Run(assembly, new Condition("as-is", [], [], null, false));
    var changed = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
    var ran = new List<string>();
    var left = new List<string>();
    foreach (var condition in conditions.Where(condition => only is null || only.Contains(condition.Name, StringComparer.Ordinal)))
    {
        if (condition.Clock is not null && faketime is null)
        {
            left.Add(condition.Name);
            continue;
        }

        ran.Add(condition.Name);
        foreach (var (test, result) in Run(assembly, condition))
        {
            // A theory row's name holds its data as the locale prints it, so a row can go by another name and still pass.
            var before = baseline.TryGetValue(test, out var known) ? known.Outcome : "Pass";
            if (before != result.Outcome)
            {
                if (!changed.TryGetValue(test, out var under))
                {
                    changed[test] = under = [];
                }

                under.Add($"{condition.Name}: {before} → {result.Outcome}");
            }
        }
    }

    unstable += changed.Count;
    var seconds = baseline.Values.Sum(result => result.Seconds);
    _ = report.Append(CultureInfo.InvariantCulture, $"\n### {name}\n\n{baseline.Count} tests, {baseline.Values.Count(result => result.Outcome == "Fail")} failing as is, {seconds:F1} s of test time. Conditions run: {string.Join(", ", ran)}.\n");
    if (left.Count > 0)
    {
        _ = report.Append(CultureInfo.InvariantCulture, $"Not run, because `faketime` is not installed: {string.Join(", ", left)}.\n");
    }

    _ = report.Append(changed.Count == 0 ? "\nNo test changed its result.\n" : "\nTests that changed their result:\n\n");
    foreach (var (test, under) in changed)
    {
        _ = report.Append(CultureInfo.InvariantCulture, $"- `{test}` ({string.Join("; ", under)})\n");
    }

    KeyValuePair<string, TestResult>[] slow = [.. baseline.OrderByDescending(entry => entry.Value.Seconds).Take(slowest)];
    var share = seconds > 0 ? 100 * slow.Sum(entry => entry.Value.Seconds) / seconds : 0;
    _ = report.Append(CultureInfo.InvariantCulture, $"\nThe {slow.Length} slowest take {share:F0}% of the test time:\n\n");
    foreach (var (test, result) in slow)
    {
        _ = report.Append(CultureInfo.InvariantCulture, $"- {result.Seconds:F2} s `{test}`\n");
    }
}

Console.WriteLine(report);
File.WriteAllText(Path.Combine(output, "diagnosis.md"), report.ToString());
Console.WriteLine($"Reports are in {output}.");
return unstable == 0 ? 0 : 1;

Dictionary<string, TestResult> Run(string assembly, Condition condition)
{
    var folder = Path.Combine(output, Path.GetFileNameWithoutExtension(assembly), condition.Name);
    if (Directory.Exists(folder))
    {
        Directory.Delete(folder, recursive: true);
    }

    _ = Directory.CreateDirectory(folder);
    var results = Path.Combine(folder, "results.xml");
    string[] command = ["dotnet", assembly, .. condition.Arguments, "-noColor", "-xml", results];
    if (condition.Clock is { } clock)
    {
        command = [faketime!, clock, .. command];
    }

    var start = new ProcessStartInfo(command[0]) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(assembly) };
    foreach (var argument in command.Skip(1))
    {
        start.ArgumentList.Add(argument);
    }

    foreach (var (name, value) in condition.Environment)
    {
        start.Environment[name] = value;
    }

    using var stop = new CancellationTokenSource();
    Thread[] burners = condition.Load ? [.. Enumerable.Range(0, Environment.ProcessorCount * 2).Select(_ => new Thread(() => Burn(stop.Token)) { IsBackground = true })] : [];
    foreach (var burner in burners)
    {
        burner.Start();
    }

    using var process = Process.Start(start) ?? throw new InvalidOperationException($"{command[0]} did not start.");
    var log = new StringBuilder();
    process.ErrorDataReceived += (_, line) =>
    {
        lock (log)
        {
            _ = log.AppendLine(line.Data);
        }
    };
    process.BeginErrorReadLine();
    var text = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    stop.Cancel();
    if (!File.Exists(results))
    {
        throw new InvalidOperationException($"{condition.Name}: {assembly} wrote no results (exit code {process.ExitCode}).\n{text}\n{log}");
    }

    // Theory rows can share a display name. One failing row is what matters, so it wins.
    return XDocument.Load(results).Descendants("test")
        .GroupBy(test => (string?)test.Attribute("name") ?? string.Empty, StringComparer.Ordinal)
        .ToDictionary(
            group => group.Key,
            group => new TestResult(
                group.Select(test => (string?)test.Attribute("result") ?? "Unknown").OrderBy(result => result != "Fail").First(),
                group.Sum(test => (double?)test.Attribute("time") ?? 0)),
            StringComparer.Ordinal);
}

static void Burn(CancellationToken stop)
{
    var spins = 0L;
    while (!stop.IsCancellationRequested)
    {
        spins++;
    }

    GC.KeepAlive(spins);
}

static string? FindOnPath(string program) => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
    .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
    .Select(folder => Path.Combine(folder, program))
    .FirstOrDefault(File.Exists);

internal sealed record Condition(string Name, string[] Arguments, KeyValuePair<string, string>[] Environment, string? Clock, bool Load);

internal sealed record TestResult(string Outcome, double Seconds);
