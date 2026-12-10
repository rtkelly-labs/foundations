namespace [[ cli_name ]];

/// <summary>What <c>info --json</c> writes. Nothing here may differ between a JIT and a native build, or parity fails.</summary>
internal sealed record InfoDocument(string Name, string Version, IReadOnlyList<string> Commands);
