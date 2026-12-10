using System.Reflection;
using System.Text.Json;
using Xunit;

namespace [[ cli_name ]].Tests;

// Behaviour specs: each runs the tool through CliRunner, in memory or against CLI_EXECUTABLE, and checks what it wrote
// and its exit code, never only that it ran. CI also runs them against /bin/echo and requires every one to fail.
public sealed class CliSpecs
{
    [Fact]
    public async Task Version_prints_the_assembly_version()
    {
        var result = await CliRunner.RunAsync("--version");

        var expected = typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.Stdout.Trim());
    }

    [Fact]
    public async Task Help_lists_the_info_command()
    {
        var result = await CliRunner.RunAsync("--help");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Describe this tool.", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Info_writes_its_document_as_json()
    {
        var result = await CliRunner.RunAsync("info", "--json");

        Assert.Equal(0, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.Equal("[[ cli_command ]]", document.RootElement.GetProperty("name").GetString());
        Assert.Equal(["info"], document.RootElement.GetProperty("commands").EnumerateArray().Select(c => c.GetString()));
    }

    [Fact]
    public async Task Info_writes_a_table_without_styling_when_redirected()
    {
        var result = await CliRunner.RunAsync("info");

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("[[ cli_command ]]", result.Stdout, StringComparison.Ordinal);
        Assert.Contains("commands", result.Stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b[", result.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unknown_command_fails_and_says_why()
    {
        var result = await CliRunner.RunAsync("no-such-command");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("no-such-command", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(result.Stdout.Trim());
    }
}
