using System.Text.Json;
using System.Text.Json.Serialization;

namespace [[ cli_name ]];

/// <summary>Every type the tool reads or writes as JSON. Reflection-based serialization is off (Common.Cli.props).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(InfoDocument))]
internal sealed partial class CliJsonContext : JsonSerializerContext;
