using Spectre.Console;

namespace [[ cli_name ]];

/// <summary>Creates a Spectre console over a writer, so commands write to whatever DotMake hands them.</summary>
internal static class Consoles
{
    /// <summary>
    /// Whether output may carry colour and styling. Spectre's own detection reads environment variables, not whether
    /// the writer is a terminal, so <see cref="CliApp" /> decides once: only the process's own, unredirected console.
    /// </summary>
    internal static bool Styled { get; set; }

    /// <summary>A console that writes to <paramref name="writer" />.</summary>
    internal static IAnsiConsole For(TextWriter writer) => AnsiConsole.Create(new AnsiConsoleSettings
    {
        Out = new AnsiConsoleOutput(writer),
        Ansi = Styled ? AnsiSupport.Detect : AnsiSupport.No,
        ColorSystem = Styled ? ColorSystemSupport.Detect : ColorSystemSupport.NoColors,
        Interactive = InteractionSupport.No,
    });
}
