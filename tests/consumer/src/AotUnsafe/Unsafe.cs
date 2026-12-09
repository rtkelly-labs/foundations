using System.Text.Json;

// Reflection-based serialization: no JsonSerializerContext, so the serializer needs metadata a native build trims away.
var json = JsonSerializer.Serialize(new Reading("unsafe", 1));
await Console.Out.WriteLineAsync(json).ConfigureAwait(false);

/// <summary>A value serialized without a source-generated context.</summary>
internal sealed record Reading(string Name, int Value);
