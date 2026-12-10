using System.Text.Json;
using System.Text.Json.Serialization;

namespace AotCli;

/// <summary>Every type the tool reads or writes as JSON. Reflection-based serialization is off (Common.Cli.props).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(InfoDocument))]
[JsonSerializable(typeof(Dataset))]
[JsonSerializable(typeof(Summary))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
