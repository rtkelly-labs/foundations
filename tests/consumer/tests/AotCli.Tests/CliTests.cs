using System.Reflection;
using System.Text.Json;
using Xunit;

namespace AotCli.Tests;

public sealed class CliTests : IDisposable
{
    private readonly DirectoryInfo _work = Directory.CreateTempSubdirectory("aotcli-tests-");

    public void Dispose() => _work.Delete(recursive: true);

    [Fact]
    public async Task Version_prints_the_assembly_version()
    {
        var result = await CliRunner.RunAsync("--version");

        var expected = typeof(CliApp).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.Stdout.Trim());
    }

    [Fact]
    public async Task Info_writes_its_document_as_json()
    {
        var result = await CliRunner.RunAsync("info", "--json");

        Assert.Equal(0, result.ExitCode);
        using var document = JsonDocument.Parse(result.Stdout);
        Assert.Equal("aotcli", document.RootElement.GetProperty("name").GetString());
        Assert.Equal(["greet", "info", "stats"], document.RootElement.GetProperty("commands").EnumerateArray().Select(c => c.GetString()));
    }

    [Fact]
    public async Task Greet_shouts_each_greeting_on_its_own_line()
    {
        var result = await CliRunner.RunAsync("greet", "World", "--shout", "--times", "2");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(["HELLO, WORLD!", "HELLO, WORLD!"], result.Stdout.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public async Task Greet_rejects_times_out_of_range()
    {
        var result = await CliRunner.RunAsync("greet", "World", "--times", "9");

        Assert.Equal(GreetCommand.UsageError, result.ExitCode);
        Assert.Contains("--times must be between 1 and 5, not 9.", result.Stderr, StringComparison.Ordinal);
        Assert.Empty(result.Stdout);
    }

    [Fact]
    public async Task Greet_rejects_a_name_that_breaks_the_pattern()
    {
        var result = await CliRunner.RunAsync("greet", "1bad");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("A name is 1 to 32 letters", result.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stats_writes_the_summary_of_a_dataset()
    {
        var input = Path.Combine(_work.FullName, "data.json");
        var output = Path.Combine(_work.FullName, "summary.json");
        await File.WriteAllTextAsync(input,
            """{"name":"d","records":[{"id":"a","value":1.5,"tags":["x","y"]},{"id":"b","value":2,"tags":["x"]}]}""",
            TestContext.Current.CancellationToken);

        var result = await CliRunner.RunAsync("stats", input, "-o", output);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("2 records, 2 tags, mean 1.75", result.Stdout.Trim());
        using var summary = JsonDocument.Parse(await File.ReadAllTextAsync(output, TestContext.Current.CancellationToken));
        Assert.Equal(2, summary.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(3.5, summary.RootElement.GetProperty("total").GetDouble());
        Assert.Equal(2, summary.RootElement.GetProperty("tags").GetProperty("x").GetInt32());
    }

    [Fact]
    public async Task Stats_reports_malformed_json_as_a_data_error()
    {
        var input = Path.Combine(_work.FullName, "bad.json");
        await File.WriteAllTextAsync(input, """{"name":""", TestContext.Current.CancellationToken);

        var result = await CliRunner.RunAsync("stats", input, "-o", Path.Combine(_work.FullName, "summary.json"));

        Assert.Equal(CliApp.DataError, result.ExitCode);
        Assert.StartsWith("error:", result.Stderr.TrimStart(), StringComparison.Ordinal);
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
