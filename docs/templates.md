# Copier templates

Each Copier run applies one template from the catalogue in `templates/`, chosen by the `template` answer. Start a
repository with `repo`, then add the others into it, as many projects as it holds. Every run writes its own answers
file under `.copier/`, so each template, and each instance of one, updates on its own.

| Template | Writes | Answers file |
| --- | --- | --- |
| `repo` | CI workflow, `.editorconfig`, `.ls-lint.yml` | `.copier/repo.yml` |
| `dotnet-solution` | `.slnx`, `paket.dependencies`, `global.json`, Paket tool pin, `Directory.Build.*`, `.globalconfig` | `.copier/dotnet-solution.yml` |
| `dotnet-library` | `src/<Name>` and `tests/<Name>.Tests`: a library, CLI or source generator, AOT-compatible by default | `.copier/dotnet-library-<Name>.yml` |
| `ts-project` | A Vite SPA, Next static app or TypeScript library in `ts_dir` | `.copier/ts-project[-<dir>].yml` |

## Composing a repository

```sh
src=gh:rtkelly-labs/foundations
uvx copier copy -d template=repo "$src" ./my-repo && cd my-repo
# A later template takes the shared answers (name, owner, pin) from an earlier answers file.
uvx copier copy --data-file .copier/repo.yml -d template=dotnet-solution "$src" .
uvx copier copy --data-file .copier/dotnet-solution.yml -d template=dotnet-library "$src" .
uvx copier copy --data-file .copier/dotnet-solution.yml -d template=dotnet-library -d library_name=MyApp.Core "$src" .
uvx copier copy --data-file .copier/repo.yml -d template=ts-project "$src" .
```

A template never edits a file another one owns. A new `dotnet-library` prints the two edits it needs: its projects
in the `.slnx` (`dotnet sln add -s src ...`, after `dotnet paket install`), and its tests in a CI shard (the
`ci_test_projects` answer of `repo`, or `ci.yml` directly). `check-conformance.cs` fails until both are made. A
`cli` project also needs `solution_cli_packages=true` in `dotnet-solution`. Name projects after the repository
(`MyApp`, `MyApp.Core`) so the CI coverage filter includes them.

To retrofit a repository that keeps its own CI workflow, solution or TypeScript package, answer `ci_workflow`,
`solution_scaffold` or `ts_scaffold` with false.

## Updating

Copier finds one answers file per run, so name it:

```sh
uvx copier update -a .copier/dotnet-library-MyApp.Core.yml
```

Every answers file except a `dotnet-library` one records `foundations_sha`. When you bump the pin, update each of
them, for example `uvx copier update -a .copier/repo.yml -d foundations_sha=<sha>`. `check-conformance.cs` fails
while they disagree.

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
`solution_scaffold` and `ts_scaffold`. `dotnet_archetype` now belongs to each `dotnet-library`, `cli` included,
until a `dotnet-cli` template replaces it. `aot_compatible=false` records the project as it is; to turn it on, run
`uvx copier update -a .copier/dotnet-library-<Name>.yml -d aot_compatible=true`. Foundations CI runs these commands
on a single-template repository and requires that only the answers files change.
