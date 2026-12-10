using System.Text.Json;
using DotMake.CommandLine;
using Spectre.Console;
using DotMakeCli = DotMake.CommandLine.Cli;

namespace [[ cli_name ]];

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
            // Aliased: in a namespace such as MyApp.Cli, a bare Cli names the namespace.
            return DotMakeCli.Run<RootCommand>(args, new CliSettings { Output = output, Error = error });
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            // The message only, never AnsiConsole.WriteException: Spectre's exception formatter is not AOT-safe
            // (RequiresDynamicCode), so it fails a native build.
            Consoles.For(error).MarkupLineInterpolated($"[red]error:[/] {ex.Message}");
            return DataError;
        }
    }
}
