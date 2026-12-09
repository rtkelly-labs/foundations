using System.Globalization;
using DotMake.CommandLine;
using Spectre.Console;

namespace [[ project_name ]];

/// <summary>
/// The root command. Replace with your commands; each is a declarative DotMake class.
/// </summary>
[CliCommand(Description = "Starter command. Replace with your own.")]
internal sealed class RootCommand
{
    /// <summary>Who to greet.</summary>
    [CliArgument(Description = "Who to greet.")]
    public string Name { get; set; } = "world";

    /// <summary>Runs the command.</summary>
    public void Run() => AnsiConsole.MarkupLineInterpolated(CultureInfo.InvariantCulture, $"{Greeter.Greet(Name)}");
}

/// <summary>The entry point.</summary>
internal static class Program
{
    private static int Main(string[] args) => Cli.Run<RootCommand>(args);
}
