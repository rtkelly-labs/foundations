#:property PublishAot=false
// Builds a command-line tool the ways it can ship, proves each build behaves like the JIT build, and measures them.
//
// Usage:
//   dotnet run <path>/cli-matrix.cs -- publish --project <csproj> --rid <rid> --out <dir>
//       [--flavours jit,aot] [--name <assembly name>] [--msbuild <arg>]...
//   dotnet run <path>/cli-matrix.cs -- parity --cases <cases.json> --oracle <exe> --candidate <label>=<exe>...
//       [--fixtures <dir>] [--work <dir>] [--timeout <seconds>]
//   dotnet run <path>/cli-matrix.cs -- bench --cases <cases.json> --tool <label>=<exe>... [--fixtures <dir>]
//       [--runs 9] [--warmups 2] [--json <file>] [--markdown <file>] [--metrics <file> --metrics-tool <label>]
//       [--scope <scope>] [--work <dir>] [--timeout <seconds>]
//
// publish: one `dotnet publish -c Release -o <out>/<flavour>` per flavour, then <out>/variants.json mapping each flavour
// to its executable, publish time, executable size and shipped size (the folder without .pdb, .dbg and .dSYM).
//   jit        framework-dependent, no RID: the parity oracle. It overrides whatever the project sets
//              (CliDistribution=none, PublishAot, SelfContained, PublishSingleFile, PublishReadyToRun, PublishTrimmed
//              all off), because a publish with no RID can otherwise infer the host RID and compile natively. The
//              script fails unless the output holds <name>.dll and <name>.runtimeconfig.json.
//   aot        -r <rid>, native AOT
//   r2r        -r <rid>, self-contained ReadyToRun in a folder (single-file composite ReadyToRun regressed on .NET 11)
//   aot-speed, aot-size   aot with OptimizationPreference Speed or Size, for a one-off investigation
// Each flavour sets its properties explicitly. --msbuild arguments come last, so they win; the jit guard still holds.
//
// cases.json, owned by the repository:
//   { "clearEnv": ["NO_COLOR", "TERM"],
//     "cases": [ { "id": "startup/version", "args": ["--version"], "bench": "startup" },
//                { "id": "throughput/small", "args": ["run", "{fixtures}/small.json", "-o", "{out}/r.json"],
//                  "outputs": ["{out}/r.json"], "bench": "throughput" } ] }
//   Case fields: id, args, and optionally cwd (default {out}), env, stdin (a file), outputs (files or folders), setup
//   (ids of cases run first in the same {out}, not compared or timed) and bench (startup | throughput). Placeholders:
//   {out}, a fresh folder per run, and {fixtures}, --fixtures or the fixtures folder next to cases.json. clearEnv
//   names variables removed from every run's environment.
//
// parity: runs every case with the oracle twice and with each candidate once, and compares exit code, stdout, stderr
// and every output. Each run's own {out} folder and tool path are replaced by placeholders first; nothing else is
// normalised. JSON is compared value by value (differences are JSON Pointers), zip archives by entry name, order and
// content hash (entries that differ only in timestamps are a note), anything else byte for byte. Only what differed
// between the two oracle runs is masked, and every mask is printed, so nondeterminism is measured, not assumed.
// Exit 0 when every candidate matches, 1 on any difference, 2 on a usage error.
//
// bench: for each case with `bench` set and each tool, warm-ups then timed runs (wall clock per process): median, min
// and max, plus peak RSS from one more run under /usr/bin/time where it exists (not on Windows). --markdown writes a
// Startup table, a Throughput table and sizes; --json the raw numbers; --metrics one tool's results as a flat metrics
// document a project can feed to its own regression check.
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

#pragma warning disable CA1303 // CI log lines, not localizable UI text

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.Error.WriteLine("usage: cli-matrix.cs publish|parity|bench [options]; see the header of this file.");
    return args.Length == 0 ? 2 : 0;
}

try
{
    var options = Options.Parse(args.Skip(1).ToArray());
    return args[0] switch
    {
        "publish" => Matrix.Publish(options),
        "parity" => Matrix.Parity(options),
        "bench" => Matrix.Bench(options),
        _ => throw new ArgumentException($"Unknown command '{args[0]}'; expected publish, parity or bench."),
    };
}
catch (ArgumentException ex)
{
    Console.Error.WriteLine($"cli-matrix: {ex.Message}");
    return 2;
}

internal static class Matrix
{
    private static readonly string[] AotProperties =
        ["-p:CliDistribution=aot", "-p:PublishAot=true", "-p:PublishSingleFile=false", "-p:PublishReadyToRun=false"];

    private static readonly Dictionary<string, string[]> Flavours = new(StringComparer.Ordinal)
    {
        ["jit"] = ["-p:CliDistribution=none", "-p:PublishAot=false", "-p:SelfContained=false", "-p:PublishSingleFile=false",
            "-p:PublishReadyToRun=false", "-p:PublishTrimmed=false"],
        ["aot"] = AotProperties,
        ["r2r"] = ["-p:CliDistribution=r2r", "-p:PublishAot=false", "-p:SelfContained=true", "-p:PublishSingleFile=false",
            "-p:PublishReadyToRun=true", "-p:PublishTrimmed=false"],
        ["aot-speed"] = [.. AotProperties, "-p:OptimizationPreference=Speed"],
        ["aot-size"] = [.. AotProperties, "-p:OptimizationPreference=Size"],
    };

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // ------------------------------------------------------------------------------------------------ publish

    internal static int Publish(Options o)
    {
        o.Allow("project", "rid", "out", "flavours", "name", "msbuild");
        var project = Path.GetFullPath(o.One("project"));
        if (!File.Exists(project))
        {
            throw new ArgumentException($"--project {project} does not exist.");
        }

        var rid = o.One("rid");
        var outDir = Path.GetFullPath(o.One("out"));
        var flavours = (o.Optional("flavours") ?? "jit,aot").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var flavour in flavours.Where(f => !Flavours.ContainsKey(f)))
        {
            throw new ArgumentException($"Unknown flavour '{flavour}'; expected {string.Join(", ", Flavours.Keys)}.");
        }

        var name = o.Optional("name") ?? AssemblyName(project);
        var extra = o.Many("msbuild");
        var manifest = new JsonObject();
        foreach (var flavour in flavours)
        {
            var dir = Path.Combine(outDir, flavour);
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }

            List<string> publish = ["publish", project, "-c", "Release", "-o", dir, "-nologo"];
            if (flavour != "jit")
            {
                publish.AddRange(["-r", rid]);
            }

            publish.AddRange(Flavours[flavour]);
            publish.AddRange(extra);
            Console.WriteLine($"== publish {flavour}: dotnet {string.Join(' ', publish)}");
            var started = Stopwatch.GetTimestamp();
            if (Exec("dotnet", publish) is var code and not 0)
            {
                Console.WriteLine($"::error::dotnet publish ({flavour}) exited {code}.");
                return 1;
            }

            var seconds = Stopwatch.GetElapsedTime(started).TotalSeconds;
            var executable = Path.Combine(dir, ExecutableName(name));
            var dll = Path.Combine(dir, name + ".dll");
            if (flavour == "jit")
            {
                if (!File.Exists(dll) || !File.Exists(Path.Combine(dir, name + ".runtimeconfig.json")))
                {
                    Console.WriteLine($"::error::The jit flavour is the parity oracle and must be a framework-dependent build, but {dir} " +
                        $"holds no {name}.dll and {name}.runtimeconfig.json. Something made it native or single-file.");
                    return 1;
                }

                executable = File.Exists(executable) ? executable : dll;
            }
            else if (!File.Exists(executable))
            {
                Console.WriteLine($"::error::No {ExecutableName(name)} in {dir}; pass --name if the assembly name differs.");
                return 1;
            }
            else if (flavour != "r2r" && File.Exists(dll))
            {
                Console.WriteLine($"::error::{dir} holds {name}.dll, so the {flavour} flavour is not a native build.");
                return 1;
            }

            manifest[flavour] = new JsonObject
            {
                ["path"] = executable,
                ["publishSeconds"] = Math.Round(seconds, 1),
                ["executableBytes"] = new FileInfo(executable).Length,
                ["shippedBytes"] = ShippedBytes(dir),
            };
            Console.WriteLine($"   {seconds:F0}s, executable {Mib(new FileInfo(executable).Length)}, shipped {Mib(ShippedBytes(dir))}");
        }

        _ = Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "variants.json"), manifest.ToJsonString(Indented));
        return 0;
    }

    private static string AssemblyName(string project)
    {
        var (code, stdout, stderr) = Capture("dotnet", ["msbuild", project, "-getProperty:AssemblyName", "-nologo"]);
        var name = stdout.Trim();
        return code == 0 && name.Length > 0
            ? name
            : throw new ArgumentException($"Could not read AssemblyName from {project} (pass --name): {stderr.Trim()}");
    }

    private static string ExecutableName(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    // Everything a user downloads: the publish folder without debug symbols.
    private static long ShippedBytes(string dir) => Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
        .Where(f => !f.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)
            && !f.EndsWith(".dbg", StringComparison.OrdinalIgnoreCase)
            && !f.Contains(".dSYM", StringComparison.Ordinal))
        .Sum(f => new FileInfo(f).Length);

    // ------------------------------------------------------------------------------------------------ parity

    internal static int Parity(Options o)
    {
        o.Allow("cases", "oracle", "candidate", "fixtures", "work", "timeout");
        var manifest = CaseManifest.Load(o.One("cases"), o.Optional("fixtures"));
        var oracle = Tool.From("oracle", o.One("oracle"));
        var candidates = o.Many("candidate").Select(Tool.Labelled).ToList();
        if (candidates.Count == 0)
        {
            throw new ArgumentException("At least one --candidate <label>=<exe> is required.");
        }

        var timeout = Timeout(o);
        using var work = WorkFolder.Create(o.Optional("work"));
        var failures = 0;
        var masked = new List<string>();
        var notes = new SortedSet<string>(StringComparer.Ordinal);
        Console.WriteLine($"Parity: {manifest.Cases.Count} case(s), oracle {oracle.Path}, candidates {string.Join(", ", candidates.Select(c => c.Label))}");

        foreach (var c in manifest.Cases)
        {
            // Every run's folder has the same length, so output that wraps a path wraps it the same way.
            var first = Execute(oracle, c, manifest, work.Run(0, c.Id), timeout);
            var second = Execute(oracle, c, manifest, work.Run(1, c.Id), timeout);
            var mask = new SortedSet<string>(StringComparer.Ordinal);
            Compare(first, second, (key, _) => mask.Add(key), notes);
            masked.AddRange(mask.Select(m => $"{c.Id}: {m}"));

            var differences = new List<string>();
            for (var i = 0; i < candidates.Count; i++)
            {
                var label = candidates[i].Label;
                var actual = Execute(candidates[i], c, manifest, work.Run(i + 2, c.Id), timeout);
                Compare(first, actual, (key, detail) =>
                {
                    if (!mask.Contains(key))
                    {
                        differences.Add($"[{label}] {key}: {detail}");
                    }
                }, notes);
            }

            Console.WriteLine($"{(differences.Count == 0 ? "PASS" : "FAIL")} {c.Id} (oracle exit {first.ExitCode})");
            foreach (var difference in differences)
            {
                Console.WriteLine($"     {difference}");
            }

            failures += differences.Count;
        }

        Console.WriteLine();
        foreach (var note in notes)
        {
            Console.WriteLine($"Note: {note}");
        }

        Console.WriteLine($"Masked as nondeterministic (differed between two oracle runs): {masked.Count}");
        foreach (var m in masked)
        {
            Console.WriteLine($"  {m}");
        }

        Console.WriteLine(failures == 0
            ? $"PARITY: all {candidates.Count} candidate(s) match the oracle on {manifest.Cases.Count} case(s)."
            : $"PARITY: {failures} difference(s).");
        return failures == 0 ? 0 : 1;
    }

    private static RunResult Execute(Tool tool, Case c, CaseManifest manifest, string outDir, TimeSpan timeout)
    {
        _ = Directory.CreateDirectory(outDir);
        foreach (var setup in c.Setup.Select(manifest.Find))
        {
            _ = Run(tool, setup, manifest, outDir, timeout);
        }

        var (code, stdout, stderr, _) = Run(tool, c, manifest, outDir, timeout);
        var files = new SortedDictionary<string, byte[]?>(StringComparer.Ordinal);
        foreach (var output in c.Outputs.Select(x => manifest.Expand(x, outDir)))
        {
            var full = Path.GetFullPath(output, outDir);
            if (Directory.Exists(full))
            {
                foreach (var file in Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories))
                {
                    files[Relative(outDir, file)] = File.ReadAllBytes(file);
                }
            }
            else
            {
                files[Relative(outDir, full)] = File.Exists(full) ? File.ReadAllBytes(full) : null;
            }
        }

        var normalise = Normaliser(outDir, tool.Path);
        foreach (var name in files.Keys.ToList())
        {
            files[name] = files[name] is { } bytes ? normalise(bytes) : null;
        }

        return new RunResult(code, normalise(stdout), normalise(stderr), files);
    }

    private static string Relative(string outDir, string path)
    {
        var relative = Path.GetRelativePath(outDir, path).Replace('\\', '/');
        return relative.StartsWith("..", StringComparison.Ordinal) ? path.Replace('\\', '/') : relative;
    }

    // Replaces each spelling of the run's own folder and of the tool's path in UTF-8 text; leaves anything else alone.
    private static Func<byte[], byte[]> Normaliser(string outDir, string toolPath)
    {
        List<(string From, string To)> spellings = [(outDir, "{out}"), (toolPath, "{tool}")];
        if (OperatingSystem.IsWindows())
        {
            spellings.Insert(0, (outDir.Replace("\\", "\\\\", StringComparison.Ordinal), "{out}"));
            spellings.Insert(1, (outDir.Replace('\\', '/'), "{out}"));
        }

        if (OperatingSystem.IsMacOS() && (outDir.StartsWith("/var/", StringComparison.Ordinal) || outDir.StartsWith("/tmp/", StringComparison.Ordinal)))
        {
            spellings.Insert(0, ("/private" + outDir, "{out}"));
        }

        var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        return bytes =>
        {
            string text;
            try
            {
                text = strict.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                return bytes;
            }

            var cleaned = spellings.Aggregate(text, (s, p) => s.Replace(p.From, p.To, StringComparison.Ordinal));
            return ReferenceEquals(cleaned, text) || cleaned == text ? bytes : strict.GetBytes(cleaned);
        };
    }

    private static void Compare(RunResult expected, RunResult actual, Action<string, string> differ, SortedSet<string> notes)
    {
        if (expected.ExitCode != actual.ExitCode)
        {
            differ("exit code", $"{expected.ExitCode} vs {actual.ExitCode} (stderr: {Clip(Encoding.UTF8.GetString(actual.Stderr))})");
        }

        CompareContent("stdout", expected.Stdout, actual.Stdout, differ, notes);
        CompareContent("stderr", expected.Stderr, actual.Stderr, differ, notes);
        foreach (var name in expected.Files.Keys.Union(actual.Files.Keys).Order(StringComparer.Ordinal))
        {
            var e = expected.Files.GetValueOrDefault(name);
            var a = actual.Files.GetValueOrDefault(name);
            if (e is null && a is null)
            {
                continue;
            }

            if (e is null || a is null)
            {
                differ(name, $"{(e is null ? "missing" : "present")} vs {(a is null ? "missing" : "present")}");
                continue;
            }

            CompareContent(name, e, a, differ, notes);
        }
    }

    private static void CompareContent(string what, byte[] expected, byte[] actual, Action<string, string> differ, SortedSet<string> notes)
    {
        if (expected.AsSpan().SequenceEqual(actual))
        {
            return;
        }

        if (ZipEntries(expected) is { } ez && ZipEntries(actual) is { } az)
        {
            if (ez.SequenceEqual(az, StringComparer.Ordinal))
            {
                _ = notes.Add($"{what}: zip entries identical; archive bytes differ (entry timestamps)");
            }
            else
            {
                differ(what, $"zip entries differ: {string.Join(", ", ez.Except(az, StringComparer.Ordinal).Concat(az.Except(ez, StringComparer.Ordinal)).Take(4))}");
            }

            return;
        }

        if (TryJson(expected) is { } ej && TryJson(actual) is { } aj)
        {
            var paths = new List<string>();
            JsonDiff(ej, aj, string.Empty, paths);
            if (paths.Count == 0)
            {
                differ(what, "same JSON values, different formatting");
            }

            foreach (var path in paths)
            {
                differ($"{what}#{path}", $"{Clip(Pointer(ej, path))} vs {Clip(Pointer(aj, path))}");
            }

            return;
        }

        var el = Encoding.UTF8.GetString(expected).ReplaceLineEndings("\n").Split('\n');
        var al = Encoding.UTF8.GetString(actual).ReplaceLineEndings("\n").Split('\n');
        var line = Enumerable.Range(0, Math.Max(el.Length, al.Length))
            .First(i => i >= el.Length || i >= al.Length || el[i] != al[i]);
        differ(what, $"line {line + 1}: '{Clip(line < el.Length ? el[line] : "(end)")}' vs '{Clip(line < al.Length ? al[line] : "(end)")}' ({expected.Length} vs {actual.Length} bytes)");
    }

    private static List<string>? ZipEntries(byte[] bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 'P' || bytes[1] != 'K' || bytes[2] != 3 || bytes[3] != 4)
        {
            return null;
        }

        try
        {
            using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
            return zip.Entries.Select(entry =>
            {
                using var stream = entry.Open();
                return $"{entry.FullName}:{entry.Length}:{Convert.ToHexString(SHA256.HashData(stream))}";
            }).ToList();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static JsonNode? TryJson(byte[] bytes)
    {
        try
        {
            return bytes.Length == 0 ? null : JsonNode.Parse(bytes);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void JsonDiff(JsonNode? e, JsonNode? a, string path, List<string> diffs)
    {
        switch (e, a)
        {
            case (JsonObject eo, JsonObject ao):
                foreach (var key in eo.Select(p => p.Key).Union(ao.Select(p => p.Key), StringComparer.Ordinal).Order(StringComparer.Ordinal))
                {
                    var escaped = key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
                    if (eo.ContainsKey(key) != ao.ContainsKey(key))
                    {
                        diffs.Add($"{path}/{escaped}");
                        continue;
                    }

                    JsonDiff(eo[key], ao[key], $"{path}/{escaped}", diffs);
                }

                break;
            case (JsonArray ea, JsonArray aa) when ea.Count == aa.Count:
                for (var i = 0; i < ea.Count; i++)
                {
                    JsonDiff(ea[i], aa[i], string.Create(CultureInfo.InvariantCulture, $"{path}/{i}"), diffs);
                }

                break;
            default:
                if (!JsonNode.DeepEquals(e, a))
                {
                    diffs.Add(path.Length == 0 ? "/" : path);
                }

                break;
        }
    }

    private static string Pointer(JsonNode? root, string path)
    {
        var node = root;
        foreach (var token in path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal)))
        {
            node = node switch
            {
                JsonObject obj => obj.TryGetPropertyValue(token, out var child) ? child : null,
                JsonArray arr when int.TryParse(token, CultureInfo.InvariantCulture, out var index) && index < arr.Count => arr[index],
                _ => null,
            };
        }

        return node?.ToJsonString() ?? "(absent)";
    }

    // ------------------------------------------------------------------------------------------------ bench

    internal static int Bench(Options o)
    {
        o.Allow("cases", "tool", "fixtures", "runs", "warmups", "json", "markdown", "metrics", "metrics-tool", "scope", "work", "timeout");
        var manifest = CaseManifest.Load(o.One("cases"), o.Optional("fixtures"));
        var tools = o.Many("tool").Select(Tool.Labelled).ToList();
        if (tools.Count == 0)
        {
            throw new ArgumentException("At least one --tool <label>=<exe> is required.");
        }

        var runs = Count(o, "runs", 9, minimum: 1);
        var warmups = Count(o, "warmups", 2, minimum: 0);
        var timeout = Timeout(o);
        var metricsTool = o.Optional("metrics-tool");
        if (o.Optional("metrics") is not null && tools.All(t => t.Label != metricsTool))
        {
            throw new ArgumentException("--metrics needs --metrics-tool naming one of the --tool labels.");
        }

        var cases = manifest.Cases.Where(c => c.Bench is not null).ToList();
        if (cases.Count == 0)
        {
            throw new ArgumentException("No case in the manifest sets \"bench\".");
        }

        var timeTool = !OperatingSystem.IsWindows() && File.Exists("/usr/bin/time") ? "/usr/bin/time" : null;
        using var work = WorkFolder.Create(o.Optional("work"));
        var results = new JsonArray();
        foreach (var c in cases)
        {
            for (var t = 0; t < tools.Count; t++)
            {
                var tool = tools[t];
                var times = new List<double>();
                var exitCode = 0;
                for (var i = -warmups; i < runs; i++)
                {
                    var outDir = work.Run(t, $"{c.Id}/{i + warmups}");
                    _ = Directory.CreateDirectory(outDir);
                    foreach (var setup in c.Setup.Select(manifest.Find))
                    {
                        _ = Run(tool, setup, manifest, outDir, timeout);
                    }

                    var (code, _, _, elapsed) = Run(tool, c, manifest, outDir, timeout);
                    if (i >= 0)
                    {
                        times.Add(elapsed.TotalMilliseconds);
                        exitCode = code;
                    }

                    Directory.Delete(outDir, recursive: true);
                }

                long? peak = timeTool is null ? null : PeakRss(timeTool, tool, c, manifest, work.Run(t, $"{c.Id}/rss"), timeout);
                times.Sort();
                var median = times.Count % 2 == 1 ? times[times.Count / 2] : (times[(times.Count / 2) - 1] + times[times.Count / 2]) / 2;
                results.Add(new JsonObject
                {
                    ["case"] = c.Id,
                    ["bench"] = c.Bench,
                    ["tool"] = tool.Label,
                    ["medianMs"] = Math.Round(median, 2),
                    ["minMs"] = Math.Round(times[0], 2),
                    ["maxMs"] = Math.Round(times[^1], 2),
                    ["runs"] = times.Count,
                    ["timesMs"] = new JsonArray([.. times.Select(x => (JsonNode)Math.Round(x, 2))]),
                    ["peakRssBytes"] = peak,
                    ["exitCode"] = exitCode,
                });
                Console.WriteLine($"{c.Id,-28} {tool.Label,-12} median {median,9:F1} ms  min {times[0],9:F1}  max {times[^1],9:F1}  peak {(peak is { } p ? Mib(p) : "n/a")}");
            }
        }

        var document = new JsonObject
        {
            ["methodology"] = $"cli-matrix-v1:{RuntimeInformation.RuntimeIdentifier}",
            ["machine"] = new JsonObject
            {
                ["os"] = RuntimeInformation.OSDescription,
                ["arch"] = RuntimeInformation.OSArchitecture.ToString(),
                ["rid"] = RuntimeInformation.RuntimeIdentifier,
                ["cpus"] = Environment.ProcessorCount,
                ["runs"] = runs,
                ["warmups"] = warmups,
            },
            ["tools"] = new JsonObject(tools.Select(t => KeyValuePair.Create(t.Label, (JsonNode?)new JsonObject
            {
                ["path"] = t.Path,
                ["executableBytes"] = new FileInfo(t.Path).Length,
                ["shippedBytes"] = ShippedBytes(Path.GetDirectoryName(t.Path)!),
            }))),
            ["results"] = results,
        };

        if (o.Optional("json") is { } jsonPath)
        {
            File.WriteAllText(jsonPath, document.ToJsonString(Indented));
        }

        var markdown = Markdown(document, [.. tools.Select(t => t.Label)]);
        if (o.Optional("markdown") is { } markdownPath)
        {
            File.WriteAllText(markdownPath, markdown);
        }
        else
        {
            Console.WriteLine();
            Console.WriteLine(markdown);
        }

        if (o.Optional("metrics") is { } metricsPath)
        {
            File.WriteAllText(metricsPath, Metrics(document, metricsTool!, o.Optional("scope") ?? $"cli/{metricsTool}").ToJsonString(Indented));
        }

        return 0;
    }

    private static long? PeakRss(string timeTool, Tool tool, Case c, CaseManifest manifest, string outDir, TimeSpan timeout)
    {
        _ = Directory.CreateDirectory(outDir);
        foreach (var setup in c.Setup.Select(manifest.Find))
        {
            _ = Run(tool, setup, manifest, outDir, timeout);
        }

        var wrapped = new Tool(tool.Label, tool.Path, timeTool, [OperatingSystem.IsMacOS() ? "-l" : "-v", tool.File, .. tool.Prefix]);
        var (_, _, stderr, _) = Run(wrapped, c, manifest, outDir, timeout);
        Directory.Delete(outDir, recursive: true);
        var text = Encoding.UTF8.GetString(stderr);
        var bsd = Regex.Match(text, @"(\d+)\s+maximum resident set size", RegexOptions.None, TimeSpan.FromSeconds(1));
        if (bsd.Success)
        {
            return long.Parse(bsd.Groups[1].Value, CultureInfo.InvariantCulture);
        }

        var gnu = Regex.Match(text, @"Maximum resident set size \(kbytes\): (\d+)", RegexOptions.None, TimeSpan.FromSeconds(1));
        return gnu.Success ? long.Parse(gnu.Groups[1].Value, CultureInfo.InvariantCulture) * 1024 : null;
    }

    private static string Markdown(JsonObject document, List<string> labels)
    {
        var machine = document["machine"]!;
        var results = document["results"]!.AsArray();
        var sb = new StringBuilder();
        _ = sb.AppendLine(CultureInfo.InvariantCulture,
            $"Machine: {machine["os"]} ({machine["arch"]}, {machine["rid"]}), {machine["cpus"]} CPUs. Median of {machine["runs"]} runs after " +
            $"{machine["warmups"]} warm-ups, wall clock per process (min-max in brackets); peak RSS from one more run.");
        _ = sb.AppendLine();
        _ = sb.AppendLine("Differences under about 5% between tools are within run-to-run noise on shared runners.");
        foreach (var (kind, title) in new[] { ("startup", "Startup"), ("throughput", "Throughput") })
        {
            _ = sb.AppendLine();
            _ = sb.AppendLine(CultureInfo.InvariantCulture, $"## {title}");
            _ = sb.AppendLine();
            var ids = results.Where(r => (string?)r!["bench"] == kind).Select(r => (string)r!["case"]!).Distinct(StringComparer.Ordinal).ToList();
            if (ids.Count == 0)
            {
                _ = sb.AppendLine(CultureInfo.InvariantCulture, $"No {kind} cases.");
                continue;
            }

            _ = sb.AppendLine(CultureInfo.InvariantCulture, $"| Case | {string.Join(" | ", labels)} |");
            _ = sb.AppendLine(CultureInfo.InvariantCulture, $"| --- |{string.Concat(labels.Select(_ => " ---: |"))}");
            foreach (var id in ids)
            {
                var cells = labels.Select(label => results.First(r => (string)r!["case"]! == id && (string)r["tool"]! == label)!).Select(r =>
                    string.Create(CultureInfo.InvariantCulture, $"{(double)r["medianMs"]!:F1} ms ({(double)r["minMs"]!:F1}-{(double)r["maxMs"]!:F1})") +
                    (r["peakRssBytes"] is { } peak ? $", {Mib((long)peak)}" : string.Empty));
                _ = sb.AppendLine(CultureInfo.InvariantCulture, $"| {id} | {string.Join(" | ", cells)} |");
            }
        }

        _ = sb.AppendLine();
        _ = sb.AppendLine("## Size");
        _ = sb.AppendLine();
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"| | {string.Join(" | ", labels)} |");
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"| --- |{string.Concat(labels.Select(_ => " ---: |"))}");
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"| executable | {string.Join(" | ", labels.Select(l => Mib((long)document["tools"]![l]!["executableBytes"]!)))} |");
        _ = sb.AppendLine(CultureInfo.InvariantCulture, $"| shipped | {string.Join(" | ", labels.Select(l => Mib((long)document["tools"]![l]!["shippedBytes"]!)))} |");
        return sb.ToString();
    }

    private static JsonObject Metrics(JsonObject document, string label, string scope)
    {
        static JsonObject Metric(double value, string format, string unit) =>
            new() { ["value"] = value.ToString(format, CultureInfo.InvariantCulture), ["unit"] = unit };

        var metrics = new JsonObject();
        foreach (var r in document["results"]!.AsArray().Where(r => (string)r!["tool"]! == label))
        {
            var id = (string)r!["case"]!;
            metrics[$"{id}/medianMs"] = Metric((double)r["medianMs"]!, "0.##", "ms");
            if (r["peakRssBytes"] is { } peak)
            {
                metrics[$"{id}/peakRssMiB"] = Metric((long)peak / 1048576.0, "0.#", "MiB");
            }
        }

        var tool = document["tools"]![label]!;
        metrics["size/executableKiB"] = Metric(Math.Round((long)tool["executableBytes"]! / 1024.0), "0", "KiB");
        metrics["size/shippedKiB"] = Metric(Math.Round((long)tool["shippedBytes"]! / 1024.0), "0", "KiB");
        return new JsonObject { ["scope"] = scope, ["methodology"] = (string?)document["methodology"], ["metrics"] = metrics };
    }

    // ------------------------------------------------------------------------------------------------ plumbing

    private static (int Code, byte[] Stdout, byte[] Stderr, TimeSpan Elapsed) Run(Tool tool, Case c, CaseManifest manifest, string outDir, TimeSpan timeout)
    {
        var start = new ProcessStartInfo(tool.File)
        {
            WorkingDirectory = c.Cwd is null ? outDir : Path.GetFullPath(manifest.Expand(c.Cwd, outDir), manifest.Directory),
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in tool.Prefix.Concat(c.Args.Select(a => manifest.Expand(a, outDir))))
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var name in manifest.ClearEnv)
        {
            _ = start.Environment.Remove(name);
        }

        foreach (var (name, value) in c.Env)
        {
            start.Environment[name] = manifest.Expand(value, outDir);
        }

        var started = Stopwatch.GetTimestamp();
        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {tool.File}.");
        using var stdout = new MemoryStream();
        using var stderr = new MemoryStream();
#pragma warning disable CA2025 // Both copies are waited for in the finally block below, before anything is disposed.
        var stdoutCopy = process.StandardOutput.BaseStream.CopyToAsync(stdout);
        var stderrCopy = process.StandardError.BaseStream.CopyToAsync(stderr);
#pragma warning restore CA2025
        bool finished;
        try
        {
            WriteStdin(process, c.Stdin is null ? null : Path.GetFullPath(manifest.Expand(c.Stdin, outDir), manifest.Directory));
            finished = process.WaitForExit(timeout);
            if (!finished)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
        finally
        {
            stdoutCopy.GetAwaiter().GetResult();
            stderrCopy.GetAwaiter().GetResult();
        }

        var elapsed = Stopwatch.GetElapsedTime(started);
        return finished
            ? (process.ExitCode, stdout.ToArray(), stderr.ToArray(), elapsed)
            : (-1, [], Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"(timed out after {timeout.TotalSeconds:F0}s)")), elapsed);
    }

    // Feeds the case's stdin file, or nothing, then closes the stream so a tool that reads stdin does not wait.
    private static void WriteStdin(Process process, string? path)
    {
        try
        {
            if (path is not null)
            {
                using var input = File.OpenRead(path);
                input.CopyTo(process.StandardInput.BaseStream);
            }

            process.StandardInput.Close();
        }
        catch (IOException)
        {
            // The tool exited without reading its input; its exit code and output still count.
        }
    }

    private static int Exec(string file, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var arg in arguments)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {file}.");
        process.WaitForExit();
        return process.ExitCode;
    }

    private static (int Code, string Stdout, string Stderr) Capture(string file, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var arg in arguments)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {file}.");
        var stderr = process.StandardError.ReadToEndAsync();
        var stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr.GetAwaiter().GetResult());
    }

    private static TimeSpan Timeout(Options o) => TimeSpan.FromSeconds(Count(o, "timeout", 300, minimum: 1));

    private static int Count(Options o, string key, int fallback, int minimum) =>
        o.Optional(key) is not { } text ? fallback
        : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value >= minimum ? value
        : throw new ArgumentException($"--{key} must be a whole number of at least {minimum}, not '{text}'.");

    private static string Mib(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1048576.0:F1} MiB");

    private static string Clip(string s)
    {
        var line = s.ReplaceLineEndings(" ").Trim();
        return line.Length > 120 ? string.Concat(line.AsSpan(0, 120), "...") : line;
    }
}

/// <summary>A program to run: <see cref="File" /> with <see cref="Prefix" /> before each case's arguments.</summary>
internal sealed record Tool(string Label, string Path, string File, string[] Prefix)
{
    // A framework-dependent build given as its .dll runs through the dotnet host.
    internal static Tool From(string label, string path)
    {
        var full = System.IO.Path.GetFullPath(path);
        return !System.IO.File.Exists(full) ? throw new ArgumentException($"{label}: {full} does not exist.")
            : full.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? new Tool(label, full, "dotnet", [full])
            : new Tool(label, full, full, []);
    }

    internal static Tool Labelled(string spec) => spec.Split('=', 2) is [{ Length: > 0 } label, { Length: > 0 } path]
        ? From(label, path)
        : throw new ArgumentException($"Expected <label>=<path>, not '{spec}'.");
}

/// <summary>One invocation of the tool and what it must leave behind.</summary>
internal sealed record Case(string Id, string[] Args, string? Cwd, Dictionary<string, string> Env, string? Stdin, string[] Outputs, string[] Setup, string? Bench);

/// <summary>What one run produced, after normalisation. A null file was named as an output but not written.</summary>
internal sealed record RunResult(int ExitCode, byte[] Stdout, byte[] Stderr, SortedDictionary<string, byte[]?> Files);

/// <summary>The repository's cases.json.</summary>
internal sealed class CaseManifest
{
    private static readonly string[] CaseFields = ["id", "args", "cwd", "env", "stdin", "outputs", "setup", "bench"];

    private CaseManifest(string directory, string fixtures, string[] clearEnv, List<Case> cases)
    {
        Directory = directory;
        Fixtures = fixtures;
        ClearEnv = clearEnv;
        Cases = cases;
    }

    internal string Directory { get; }

    internal string Fixtures { get; }

    internal string[] ClearEnv { get; }

    internal List<Case> Cases { get; }

    internal Case Find(string id) => Cases.First(c => c.Id == id);

    internal string Expand(string value, string outDir) =>
        value.Replace("{out}", outDir, StringComparison.Ordinal).Replace("{fixtures}", Fixtures, StringComparison.Ordinal);

    internal static CaseManifest Load(string path, string? fixtures)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
        {
            throw new ArgumentException($"--cases {full} does not exist.");
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(File.ReadAllBytes(full));
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"{full} is not JSON: {ex.Message}", ex);
        }

        if (root is not JsonObject obj || obj["cases"] is not JsonArray array)
        {
            throw new ArgumentException($"{full} must be an object with a \"cases\" array.");
        }

        foreach (var key in obj.Select(p => p.Key).Where(k => k is not ("cases" or "clearEnv")))
        {
            throw new ArgumentException($"{full}: unknown field \"{key}\".");
        }

        var cases = new List<Case>();
        foreach (var node in array)
        {
            if (node is not JsonObject c)
            {
                throw new ArgumentException($"{full}: every case must be an object.");
            }

            var id = Text(c, "id") ?? throw new ArgumentException($"{full}: a case has no \"id\".");
            foreach (var key in c.Select(p => p.Key).Where(k => !CaseFields.Contains(k, StringComparer.Ordinal)))
            {
                throw new ArgumentException($"{full}: case {id} has an unknown field \"{key}\".");
            }

            var bench = Text(c, "bench");
            if (bench is not (null or "startup" or "throughput"))
            {
                throw new ArgumentException($"{full}: case {id} has bench \"{bench}\"; expected startup or throughput.");
            }

            var env = c["env"] switch
            {
                null => [],
                JsonObject e => e.ToDictionary(p => p.Key, p => p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s
                    : throw new ArgumentException($"{full}: case {id} env {p.Key} must be a string."), StringComparer.Ordinal),
                _ => throw new ArgumentException($"{full}: case {id} env must be an object."),
            };
            cases.Add(new Case(id, Strings(c, "args", id) ?? throw new ArgumentException($"{full}: case {id} has no \"args\"."),
                Text(c, "cwd"), env, Text(c, "stdin"), Strings(c, "outputs", id) ?? [], Strings(c, "setup", id) ?? [], bench));
        }

        foreach (var duplicate in cases.GroupBy(c => c.Id, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            throw new ArgumentException($"{full}: case id {duplicate.Key} appears more than once.");
        }

        foreach (var c in cases)
        {
            foreach (var setup in c.Setup.Where(s => s == c.Id || cases.All(x => x.Id != s)))
            {
                throw new ArgumentException($"{full}: case {c.Id} has setup \"{setup}\", which is not another case.");
            }
        }

        var directory = Path.GetDirectoryName(full)!;
        return new CaseManifest(directory, Path.GetFullPath(fixtures ?? Path.Combine(directory, "fixtures")),
            Strings(obj, "clearEnv", "clearEnv") ?? [], cases);
    }

    private static string? Text(JsonObject obj, string key) => obj[key] switch
    {
        null => null,
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        _ => throw new ArgumentException($"\"{key}\" must be a string."),
    };

    private static string[]? Strings(JsonObject obj, string key, string owner) => obj[key] switch
    {
        null => null,
        JsonArray a => [.. a.Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s
            : throw new ArgumentException($"{owner}: every item of \"{key}\" must be a string."))],
        _ => throw new ArgumentException($"{owner}: \"{key}\" must be an array of strings."),
    };
}

/// <summary>A scratch folder holding one subfolder per run, removed afterwards unless the caller named it.</summary>
internal sealed class WorkFolder : IDisposable
{
    private readonly bool _owned;

    private WorkFolder(string root, bool owned)
    {
        Root = root;
        _owned = owned;
    }

    internal string Root { get; }

    internal static WorkFolder Create(string? path) => path is null
        ? new WorkFolder(System.IO.Directory.CreateTempSubdirectory("cli-matrix-").FullName, owned: true)
        : new WorkFolder(System.IO.Directory.CreateDirectory(Path.GetFullPath(path)).FullName, owned: false);

    // Two-digit slots keep every run's folder the same length.
    internal string Run(int slot, string id) =>
        Path.Combine(Root, slot.ToString("00", CultureInfo.InvariantCulture), id.Replace('/', '_').Replace('\\', '_'));

    public void Dispose()
    {
        if (_owned)
        {
            try
            {
                System.IO.Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}

/// <summary><c>--key value</c> pairs; a key may repeat.</summary>
internal sealed class Options
{
    private readonly Dictionary<string, List<string>> _values;

    private Options(Dictionary<string, List<string>> values) => _values = values;

    internal static Options Parse(string[] args)
    {
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
            {
                throw new ArgumentException($"Expected --option value at '{args[i]}'.");
            }

            var key = args[i][2..];
            if (!values.TryGetValue(key, out var list))
            {
                values[key] = list = [];
            }

            list.Add(args[i + 1]);
        }

        return new Options(values);
    }

    internal void Allow(params string[] keys)
    {
        foreach (var key in _values.Keys.Where(k => !keys.Contains(k, StringComparer.Ordinal)))
        {
            throw new ArgumentException($"Unknown option --{key}.");
        }
    }

    internal string One(string key) => Optional(key) ?? throw new ArgumentException($"--{key} is required.");

    internal string? Optional(string key) => _values.TryGetValue(key, out var v)
        ? v.Count == 1 ? v[0] : throw new ArgumentException($"--{key} may be given only once.")
        : null;

    internal List<string> Many(string key) => _values.TryGetValue(key, out var v) ? v : [];
}
