using DotMake.CommandLine;

namespace AotCli;

/// <summary>
/// The root command. It has no handler, so with no subcommand DotMake shows help; it also adds <c>--help</c> and
/// <c>--version</c>.
/// </summary>
[CliCommand(Description = "A sample tool that greets, describes itself and summarises datasets.")]
internal sealed class RootCommand;
