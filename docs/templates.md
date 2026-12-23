# Copier templates

Each Copier run applies one template from the catalogue in `templates/`, chosen by the `template` answer. Start a
repository with `repo`, then add the others into it, as many projects as it holds. Every run writes its own answers
file under `.copier/`, so each template, and each instance of one, updates on its own.

| Template | Writes | Answers file |
| --- | --- | --- |
| `repo` | CI workflow, `.editorconfig`, `.ls-lint.yml` | `.copier/repo.yml` |
| `dotnet-solution` | `.slnx`, `paket.dependencies`, `global.json`, Paket tool pin, `Directory.Build.*`, `.globalconfig` | `.copier/dotnet-solution.yml` |
| `dotnet-library` | `src/<Name>` and `tests/<Name>.Tests`: a library, CLI or source generator, AOT-compatible by default | `.copier/dotnet-library-<Name>.yml` |
| `dotnet-cli` | `src/<Name>` and `tests/<Name>.Tests`: a CLI shipped as native binaries, `matrix/<command>/cases.json`, `.github/workflows/cli-<command>.yml` | `.copier/dotnet-cli-<Name>.yml` |
| `ts-project` | A Vite SPA, Next static app or TypeScript library in `ts_dir` | `.copier/ts-project[-<dir>].yml` |

## Composing a repository

```sh
src=gh:rtkelly-labs/foundations
uvx copier copy -d template=repo "$src" ./my-repo && cd my-repo
# A later template takes the shared answers (name, owner, pin) from an earlier answers file.
uvx copier copy --data-file .copier/repo.yml -d template=dotnet-solution "$src" .
uvx copier copy --data-file .copier/dotnet-solution.yml -d template=dotnet-library "$src" .
uvx copier copy --data-file .copier/dotnet-solution.yml -d template=dotnet-library -d library_name=MyApp.Core "$src" .
uvx copier copy --data-file .copier/dotnet-solution.yml -d template=dotnet-cli -d cli_name=MyApp.Cli "$src" .
uvx copier copy --data-file .copier/repo.yml -d template=ts-project "$src" .
```

A template never edits a file another one owns. A new `dotnet-library` prints the two edits it needs: its projects
in the `.slnx` (`dotnet sln add -s src ...`, after `dotnet paket install`), and its tests in a CI shard (the
`ci_test_projects` answer of `repo`, or `ci.yml` directly). `check-conformance.cs` fails until both are made. A
`cli` project also needs `solution_cli_packages=true` in `dotnet-solution`, and a repository that multi-targets lists
its frameworks in `target_frameworks` (see "Multi-targeting" in README.md). Name projects after the repository
(`MyApp`, `MyApp.Core`) so the CI coverage filter includes them.

## Adding a CLI

`dotnet-cli` adds one command-line tool that ships as a native binary per runtime identifier (RID). It builds on
`Common.Cli.props`, `cli-matrix.cs` and the `dotnet-cli-native.yml` workflow (see README.md):

- `src/<Name>`: the CLI. Its csproj sets `CliDistribution` and `IsAotCompatible`, then imports `Common.Cli.props`.
  A DotMake root command, and an `info --json` command that writes JSON only through a source-generated
  `JsonSerializerContext`. Errors print the exception's message: Spectre's `AnsiConsole.WriteException` is not
  AOT-safe.
- `tests/<Name>.Tests`: unit tests in memory, and `CliSpecs`, which run in memory or, with `CLI_EXECUTABLE` set,
  against a binary. Every other test skips then, so a stand-in such as `/bin/echo` passes nothing.
- `matrix/<command>/cases.json`: the parity and bench cases, one folder per CLI.
- `.github/workflows/cli-<command>.yml`: calls `dotnet-cli-native.yml` at the pinned commit. Its `cli-<command>` job
  is the check to require.

| Question | Default | Meaning |
| --- | --- | --- |
| `cli_name` | the solution name | Project name and namespace |
| `cli_command` | `cli_name` in lower case, dots as hyphens | The command users type, and the executable's name |
| `cli_distribution` | `aot` | `aot` (native AOT) or `r2r` (self-contained ReadyToRun) |
| `cli_invariant_globalization` | `true` | No ICU needed on the host; `false` keeps culture-aware text |
| `cli_rids` | `linux-x64`, `linux-arm64`, `osx-arm64`, `win-x64` | Also `osx-x64` and `win-arm64` |
| `cli_all_rids_on_pr` | `false` | If false, a pull request builds `linux-x64` only, and the full set runs on `main`, on the schedule, on manual runs and on pull requests labelled `native` |
| `cli_specs` | `true` | Generate `CliSpecs` and run them against each binary |
| `cli_parity` | `true` | Generate `matrix/<command>/cases.json` and prove each binary matches the JIT build |
| `cli_bench` | `true` | Benchmark JIT against native weekly and on manual runs (needs `cli_parity`) |
| `cli_dotnet_tool` | `false` | Also pack a framework-dependent `dotnet tool` |

It needs a `foundations_sha` of c225faf22f6b4628650247f191a3d0263fb8cf59 or later, the first commit with
`Common.Cli.props`, `cli-matrix.cs` and `dotnet-cli-native.yml`; bump an older pin first. The CLI's assembly is named
after `cli_command`, and coverlet matches names case-sensitively, so the CI workflow from `repo` also includes
`[<project_name in lower case>*]*`. A command that does not start with the repository name needs its own
`--coverlet-include` in `test-args`.

The after-copy message lists three edits, and `check-conformance.cs` fails until all three are made: the CLI
packages in the Paket `Main` group (`solution_cli_packages=true` in `dotnet-solution`), the projects in the `.slnx`,
and the tests in a CI shard. With a `dotnet-cli` answers file present, conformance also checks:

- the CLI sets `IsAotCompatible` and imports `Common.Cli.props` after it sets `CliDistribution`;
- every project the CLI references, transitively, sets `IsAotCompatible` (test and netstandard projects are exempt);
- the tests project sets `JsonSerializerIsReflectionEnabledByDefault` to false;
- the Paket `Build` group lists `Common.Cli.props` and `cli-matrix.cs`, and a workflow calls `dotnet-cli-native.yml`
  for the CLI.

### From `dotnet-library`'s `cli` archetype

The `cli` archetype still renders and updates as before, so existing answers files keep working. A new CLI should
use `dotnet-cli`. To move one over, apply `dotnet-cli` with `-d cli_name=<Name>` on a branch (Copier asks before it
overwrites each existing file), keep your own commands in place of the starter, and delete `.copier/dotnet-library-<Name>.yml`.

To retrofit a repository that keeps its own CI workflow, solution or TypeScript package, answer `ci_workflow`,
`solution_scaffold` or `ts_scaffold` with false.

## Updating

Copier finds one answers file per run, so name it:

```sh
uvx copier update -a .copier/dotnet-library-MyApp.Core.yml
```

Every answers file except a `dotnet-library` one records `foundations_sha`. When you bump the pin, update each of
them, for example `uvx copier update -a .copier/repo.yml -d foundations_sha=<sha>`. `check-conformance.cs` fails
while they disagree. Enabling `workflow_lint` in `repo` needs `foundations_sha`
`dda71856aca0b5b20f8af9d8e52e0a6ca207cc78` or later; pass `-d workflow_lint=false` if keeping an older pin.

## Migrating from the single template

Repositories generated before the catalogue keep every answer in `.copier-answers.yml`. A plain `uvx copier update`
now stops with an error, because updating them as one template would delete the files that moved to the others.
Migrate once, on a clean working tree:

```sh
# 1. Take the last single-template version, then commit.
uvx copier update --defaults --vcs-ref 0c295916a53fc61f1583ab4eefabe2032cdc2bbe
# 2. Write one answers file per template. --skip '*' leaves every existing file as it is.
migrate() { uvx copier copy --defaults --skip '*' --data-file .copier-answers.yml "$@" gh:rtkelly-labs/foundations .; }
migrate -d template=repo
migrate -d template=dotnet-solution                         # stack dotnet or fullstack
migrate -d template=dotnet-library -d aot_compatible=false  # the same, with starter projects
migrate -d template=ts-project                              # stack ts-ui or fullstack
git rm .copier-answers.yml
```

The answers keep their names, so the migration maps them. `scaffold_starter_projects` becomes `ci_workflow`,
`solution_scaffold` and `ts_scaffold`. `dotnet_archetype` now belongs to each `dotnet-library`, `cli` included;
see "From `dotnet-library`'s `cli` archetype" for moving a CLI to `dotnet-cli`. `aot_compatible=false` records the project as it is; to turn it on, run
`uvx copier update -a .copier/dotnet-library-<Name>.yml -d aot_compatible=true`. Foundations CI runs these commands
on a single-template repository and requires that only the answers files change.
