using System.Globalization;
using System.Text.Json;
using DotMake.CommandLine;

namespace AotCli;

/// <summary><c>stats</c>: reads a dataset and writes its summary. The throughput case for benchmarks.</summary>
[CliCommand(Name = "stats", Description = "Summarise a JSON dataset.", Parent = typeof(RootCommand))]
internal sealed class StatsCommand
{
    /// <summary>The dataset to read.</summary>
    [CliArgument(Description = "Dataset file", ValidationRules = CliValidationRules.ExistingFile)]
    public FileInfo Input { get; set; } = null!;

    /// <summary>Where to write the summary.</summary>
    [CliOption(Description = "Summary file to write", Alias = "-o")]
    public FileInfo Output { get; set; } = null!;

    /// <summary>Reads the dataset and writes its summary.</summary>
    public async Task<int> RunAsync(CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        Dataset dataset;
        var input = Input.OpenRead();
        await using (input.ConfigureAwait(false))
        {
            dataset = await JsonSerializer.DeserializeAsync(input, CliJsonContext.Default.Dataset, context.CancellationToken).ConfigureAwait(false)
                ?? throw new InvalidDataException($"{Input.Name} holds no dataset.");
        }

        var summary = Summarise(dataset);
        var output = Output.Create();
        await using (output.ConfigureAwait(false))
        {
            await JsonSerializer.SerializeAsync(output, summary, CliJsonContext.Default.Summary, context.CancellationToken).ConfigureAwait(false);
        }

        await context.Output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture,
            $"{summary.Count} records, {summary.Tags.Count} tags, mean {summary.Mean:0.###}")).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Counts, totals and per-tag counts, in a stable order.</summary>
    internal static Summary Summarise(Dataset dataset)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        var records = dataset.Records;
        var tags = new SortedDictionary<string, int>(StringComparer.Ordinal);
        if (records.Count == 0)
        {
            return new Summary(dataset.Name, 0, 0, 0, 0, 0, tags);
        }

        foreach (var tag in records.SelectMany(r => r.Tags))
        {
            tags[tag] = tags.GetValueOrDefault(tag) + 1;
        }

        var total = records.Sum(r => r.Value);
        return new Summary(dataset.Name, records.Count, total, Math.Round(total / records.Count, 6), records.Min(r => r.Value), records.Max(r => r.Value), tags);
    }
}
