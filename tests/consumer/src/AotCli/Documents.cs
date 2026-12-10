namespace AotCli;

/// <summary>What <c>info --json</c> writes. Nothing here may differ between a JIT and a native build.</summary>
internal sealed record InfoDocument(string Name, string Version, IReadOnlyList<string> Commands);

/// <summary>The input of <c>stats</c>.</summary>
internal sealed record Dataset(string Name, IReadOnlyList<DataRecord> Records);

/// <summary>One record of a <see cref="Dataset" />.</summary>
internal sealed record DataRecord(string Id, double Value, IReadOnlyList<string> Tags);

/// <summary>The output of <c>stats</c>.</summary>
internal sealed record Summary(string Name, int Count, double Total, double Mean, double Min, double Max, SortedDictionary<string, int> Tags);
