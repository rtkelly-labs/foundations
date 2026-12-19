using System.Diagnostics;
using Xunit;

namespace [[ cli_name ]].Tests;

/// <summary>What one run of the tool produced.</summary>
internal sealed record CliResult(int ExitCode, string Stdout, string Stderr);

/// <summary>
/// Runs the tool in memory, or starts the executable named by <c>CLI_EXECUTABLE</c> when it is set. Every assertion on
/// a result checks content (exact text, parsed JSON values, exit codes), so a stand-in such as <c>/bin/echo</c> fails
/// every test that runs against it. A test that does not go through this runner calls <see cref="SkipAgainstExecutable" />.
/// </summary>
internal static class CliRunner
{
    /// <summary>The executable under test, or null to run in memory.</summary>
    internal static string? Executable { get; } = Environment.GetEnvironmentVariable("CLI_EXECUTABLE") is { Length: > 0 } path
        ? Path.GetFullPath(path)
        : null;

    /// <summary>Runs the tool with <paramref name="args" />.</summary>
    internal static async Task<CliResult> RunAsync(params string[] args)
    {
        if (Executable is null)
        {
            using var output = new StringWriter();
            using var error = new StringWriter();
            var code = CliApp.Run(args, output, error);
            return new CliResult(code, output.ToString(), error.ToString());
        }

        var start = new ProcessStartInfo(Executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        // Output styling must not depend on the runner's own environment.
        foreach (var name in new[] { "NO_COLOR", "FORCE_COLOR", "TERM", "COLUMNS" })
        {
            _ = start.Environment.Remove(name);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Could not start {Executable}.");
        var cancellation = TestContext.Current.CancellationToken;
        var stdout = process.StandardOutput.ReadToEndAsync(cancellation);
        var stderr = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            await process.WaitForExitAsync(cancellation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Disposing a Process does not end it, so a cancelled test would leave the tool running.
            process.Kill(entireProcessTree: true);
            throw;
        }

        return new CliResult(process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    /// <summary>Skips a test that only means something in memory.</summary>
    internal static void SkipAgainstExecutable()
    {
        if (Executable is not null)
        {
            Assert.Skip("Runs only in memory: CLI_EXECUTABLE is set.");
        }
    }
}
