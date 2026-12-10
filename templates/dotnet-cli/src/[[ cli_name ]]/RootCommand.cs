using DotMake.CommandLine;

namespace [[ cli_name ]];

/// <summary>
/// The root command. It has no handler, so with no subcommand DotMake shows help; it also adds <c>--help</c> and
/// <c>--version</c>. Each subcommand is a class marked <c>[CliCommand(Parent = typeof(RootCommand))]</c>.
/// </summary>
[CliCommand(Description = "The [[ cli_command ]] command-line tool.")]
internal sealed class RootCommand;
