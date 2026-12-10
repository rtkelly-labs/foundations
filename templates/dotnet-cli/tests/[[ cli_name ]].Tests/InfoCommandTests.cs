using System.Text.Json;
using Xunit;

namespace [[ cli_name ]].Tests;

// Unit tests call the code directly, so they mean nothing against an executable and skip when CLI_EXECUTABLE is set.
public sealed class InfoCommandTests
{
    [Fact]
    public void Describe_names_the_command_and_lists_its_subcommands()
    {
        CliRunner.SkipAgainstExecutable();

        var document = InfoCommand.Describe();

        Assert.Equal("[[ cli_command ]]", document.Name);
        Assert.Equal(["info"], document.Commands);
        Assert.DoesNotContain("+", document.Version, StringComparison.Ordinal);
    }

    [Fact]
    public void The_json_context_round_trips_the_info_document()
    {
        CliRunner.SkipAgainstExecutable();
        var document = InfoCommand.Describe();

        var json = JsonSerializer.Serialize(document, CliJsonContext.Default.InfoDocument);
        var actual = JsonSerializer.Deserialize(json, CliJsonContext.Default.InfoDocument);

        Assert.NotNull(actual);
        Assert.Equal(document.Name, actual.Name);
        Assert.Equal(document.Version, actual.Version);
        Assert.Equal(document.Commands, actual.Commands);
    }

    // JsonSerializerIsReflectionEnabledByDefault=false reaches the test host: a call without a context throws here too,
    // so a unit test catches it before a native build does.
    [Fact]
    public void Reflection_based_json_is_off_in_the_test_host()
    {
        CliRunner.SkipAgainstExecutable();

#pragma warning disable IL2026, IL3050 // The reflection-based call is the point of the test.
        var error = Assert.Throws<InvalidOperationException>(() => JsonSerializer.Serialize(new { Name = "x" }));
#pragma warning restore IL2026, IL3050

        Assert.Contains("Reflection-based serialization has been disabled", error.Message, StringComparison.Ordinal);
    }
}
