using DotMake.CommandLine;
using Spectre.Console;

namespace AotCli;

/// <summary><c>greet</c>: an argument with a pattern, an allowed-values option and a range check.</summary>
[CliCommand(Name = "greet", Description = "Greet someone.", Parent = typeof(RootCommand))]
internal sealed class GreetCommand
{
    /// <summary>The exit code for a value the parser accepted but the command rejects (EX_USAGE).</summary>
    internal const int UsageError = 64;

    /// <summary>Who to greet.</summary>
    [CliArgument(Description = "Who to greet", ValidationPattern = "^[A-Za-z][A-Za-z -]{0,31}$",
        ValidationMessage = "A name is 1 to 32 letters, spaces or hyphens, starting with a letter.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>How many times to greet, 1 to 5.</summary>
    [CliOption(Description = "How many times to greet (1-5)", Alias = "-n")]
    public int Times { get; set; } = 1;

    /// <summary>Shout the greeting.</summary>
    [CliOption(Description = "Shout the greeting")]
    public bool Shout { get; set; }

    /// <summary>How to lay the greeting out.</summary>
    [CliOption(Description = "Layout", AllowedValues = ["plain", "rule", "panel"])]
    public string Style { get; set; } = "plain";

    /// <summary>Writes the greeting.</summary>
    public int Run(CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (Times is < 1 or > 5)
        {
            Consoles.For(context.Error).MarkupLine($"[red]--times must be between 1 and 5, not {Times}.[/]");
            return UsageError;
        }

        var text = $"Hello, {Name}!";
        if (Shout)
        {
            text = text.ToUpperInvariant();
        }

        var console = Consoles.For(context.Output);
        for (var i = 0; i < Times; i++)
        {
            switch (Style)
            {
                case "rule":
                    console.Write(new Rule(Markup.Escape(text)));
                    break;
                case "panel":
                    console.Write(new Panel(Markup.Escape(text)).Header("greet"));
                    break;
                default:
                    console.WriteLine(text);
                    break;
            }
        }

        return 0;
    }
}
