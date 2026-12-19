using System.Reflection;
using System.Text.Json;
using DotMake.CommandLine;
using Spectre.Console;

namespace [[ cli_name ]];

/// <summary><c>info</c>: describes the tool, as a table or as JSON through the source-generated context.</summary>
[CliCommand(Name = "info", Description = "Describe this tool.", Parent = typeof(RootCommand))]
internal sealed class InfoCommand
{
    /// <summary>Write JSON instead of a table.</summary>
    [CliOption(Description = "Write JSON")]
    public bool Json { get; set; }

    /// <summary>Writes the description.</summary>
    public void Run(CliContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var document = Describe();
        if (Json)
        {
            // Always through CliJsonContext: reflection-based serialization is off (Common.Cli.props) in the JIT build
            // and the tests as well as in the native binary.
            context.Output.WriteLine(JsonSerializer.Serialize(document, CliJsonContext.Default.InfoDocument));
            return;
        }

        var table = new Table().AddColumn("Key").AddColumn("Value");
        _ = table.AddRow("name", Markup.Escape(document.Name));
        _ = table.AddRow("version", Markup.Escape(document.Version));
        _ = table.AddRow("commands", Markup.Escape(string.Join(", ", document.Commands)));
        Consoles.For(context.Output).Write(table);
    }

    /// <summary>The tool's name, version and commands.</summary>
    internal static InfoDocument Describe()
    {
        var version = typeof(InfoCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        return new InfoDocument("[[ cli_command ]]", version.Split('+')[0], ["info"]);
    }
}
