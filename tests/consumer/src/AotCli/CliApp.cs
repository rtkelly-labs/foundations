using System.Text.Json;
using DotMake.CommandLine;
using Spectre.Console;

namespace AotCli;

/// <summary>The entry point, shared by <c>Program.cs</c> and the in-memory tests.</summary>
internal static class CliApp
{
    /// <summary>The exit code for input the tool cannot read, as in BSD <c>sysexits.h</c> (EX_DATAERR).</summary>
    internal const int DataError = 65;

    /// <summary>Parses <paramref name="args" />, runs the chosen command and returns its exit code.</summary>
    internal static int Run(string[] args, TextWriter output, TextWriter error)
    {
        Consoles.Styled = ReferenceEquals(output, Console.Out) && ReferenceEquals(error, Console.Error)
            && !Console.IsOutputRedirected && !Console.IsErrorRedirected
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("NO_COLOR"));
        try
        {
            return Cli.Run<RootCommand>(args, new CliSettings { Output = output, Error = error });
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            // The message only. Spectre's WriteException is marked RequiresDynamicCode ("ExceptionFormatter is
            // currently not supported for AOT"), so a native CLI cannot render stack traces through it.
            Consoles.For(error).MarkupLineInterpolated($"[red]error:[/] {ex.Message}");
            return DataError;
        }
    }
}
