# foundations

Shared build and CI tooling for the rtkelly-labs ecosystem. Today it holds the C# baseline. A repo pulls it in
through mechanisms it already uses, pinned to one commit.

| Path | What it is | How a repo uses it |
| --- | --- | --- |
| `dotnet/Common.props` | Shared MSBuild settings: nullable, warnings as errors, analyzers, deterministic builds, banned APIs | Imported first from `Directory.Build.props` |
| `dotnet/Common.globalconfig` | Shared analyzer severities: readonly values and unused-code checks | Added by `Common.props`; override in `.editorconfig` |
| `dotnet/Common.Pack.props`, `Common.Pack.targets` | Opt-in packing & SourceLink defaults; [NuGet's pack](docs/packing.md) | Imported after `Common.props` in packable repos |
| `dotnet/Common.Tests.props` | Opt-in test project defaults (MTP, non-packable, test `NoWarn`) | Imported in `tests/Directory.Build.props` |
| `dotnet/Common.Cli.props` | Opt-in CLI settings: native AOT or ReadyToRun by `CliDistribution`, AOT analyzers, no reflection JSON, invariant globalization | Imported from the CLI's csproj after it sets `CliDistribution` |
| `dotnet/Common.TargetFramework.targets` | Gives a project that names no framework `net11.0`, after its project file, so `TargetFrameworks` multi-targets | Imported by `Common.props` when the `Build` group lists it |
| `dotnet/Common.targets` | Sets `PrivateAssets` on Paket's package references after restore | Imported from `Directory.Build.targets` |
| `dotnet/BannedSymbols.txt` | Globally banned APIs (legacy collections, mutable list batch ops, `Console.Write*`, `Task.Run`, `DateTime.Now`, `System.Text.Json.Nodes`) | Added by `Common.props`; extend in root `BannedSymbols.txt` |
| `dotnet/analyzers/Foundations.Analyzers/` | Prototype C# Roslyn analyzer (`FND001`) banning silent `catch` blocks ([contract](docs/fnd001-silent-catch.md)) | Prototype here before promotion into `Diffra.Guardrails`; twin rule `foundations/no-silent-catch` lives in `ts/eslint/` |
| `dotnet/base-packages.json` | Canonical Paket `Main`-group headers, base package pin policies, coupled pairs, and version floors | Read by `check-conformance.cs` |
| `dotnet/scripts/coverage-floor.cs` | Line and branch coverage ratchet over coverlet JSON reports | Run by the reusable workflow |
| `dotnet/scripts/cli-matrix.cs` | Publishes JIT/AOT/ReadyToRun flavours, checks parity against JIT, and benchmarks startup and throughput | `dotnet run` locally or in CI |
| `dotnet/scripts/require-jobs-succeeded.cs` | Fails unless every needed job succeeded or was skipped | `dotnet run` from an aggregate `ci` job |
| `dotnet/scripts/check-conformance.cs` | Verifies Copier answers, SHA parity, Paket, `.slnx`, `git-pins.json`, and TS UI invariants | `dotnet run` in CI or locally |
| `dotnet/scripts/git-restore.cs` | Shallow sparse git restore for `git-pins.json` ([design](docs/shallow-git-restore.md)) | `dotnet run`, `dotnet-ci.yml`, or `.github/actions/git-restore` |
| `.github/actions/git-restore` | Composite action caching and running `git-restore.cs` | `uses: rtkelly-labs/foundations/.github/actions/git-restore@<sha>` |
| `ts/` | Shared TypeScript (`tsconfig.*.json`), ESLint (`base.mjs`, `react.mjs`), and `ls-lint.yml` baseline (`@rtkelly-labs/foundations-ts`) | Installed from this repo at a pinned commit (`github:rtkelly-labs/foundations#<sha>&path:/ts`; not on npm yet), then extended from `tsconfig.json` and `eslint.config.mjs` |
| `copier.yml` + `templates/*/` | Copier templates that compose in one repository | See [docs/templates.md](docs/templates.md) |
| `.github/workflows/dotnet-ci.yml` | Reusable .NET workflow: analyze, format, sharded tests with coverage, coverage ratchet | `uses:` from the repo's CI |
| `.github/workflows/ts-ci.yml` | Reusable TypeScript UI workflow: pnpm install, lint, typecheck, test, build, optional token check | `uses:` from the repo's CI |
| `docs/repo-docs.md` | The docs standard: what a repository's docs hold, what stays out, how links work | Read it; the check covers the rules a script can decide |
| `dotnet/scripts/docs-check.cs` | Checks Markdown against the docs standard: links, plan headings, plan files, word budgets, forbidden text | `dotnet run`, or the docs workflow |
| `.github/workflows/docs.yml` | Reusable workflow running the docs check; works in any repository | `uses:` from the repo's CI |

See [VISION.md](VISION.md) for the high-level purpose and boundaries.

## Scaffolding and evolving repositories with Copier

Each run applies one template:

```sh
uvx copier copy -d template=repo gh:rtkelly-labs/foundations ./my-repo && cd my-repo
uvx copier copy --data-file .copier/repo.yml -d template=dotnet-solution gh:rtkelly-labs/foundations .
uvx copier update -a .copier/repo.yml   # one answers file per run
```

[docs/templates.md](docs/templates.md) lists the templates and migrates older repositories, where a plain
`uvx copier update` refuses to run.

## Adopting it in a C# repo

Choose one commit and pin its full SHA everywhere below, keeping files and workflow in step.

### 1. Fetch the files with Paket

Add a `Build` group to `paket.dependencies` with a single `git` pin. Do not add `source` or `nuget` lines to it.

```
group Build
  git https://github.com/rtkelly-labs/foundations.git <sha>
```

Paket clones the public repository into `paket-files/build/github.com/rtkelly-labs/foundations/` without a token (legacy `github` pins need an [auth key](docs/paket-auth.md)).

Then do three things:

- Run `dotnet paket install`. Only the new `GROUP Build` block should appear in `paket.lock`.
- Add `paket-files/` to `.gitignore`.
- Restore with `dotnet paket restore` before anything else evaluates a project: `Directory.Build.props` imports the restored files.

```sh
dotnet tool restore && dotnet paket restore
```

### 2. Import the settings

`Directory.Build.props`:

```xml
<Project>
  <Import Project="$(MSBuildThisFileDirectory)paket-files/build/github.com/rtkelly-labs/foundations/dotnet/Common.props" />

  <!-- The coverage ratchet reads these literally from this file. -->
  <PropertyGroup>
    <CoverageFloor>80</CoverageFloor>
    <CoverageTarget>95</CoverageTarget>
    <CoverageSlack>2</CoverageSlack>
  </PropertyGroup>
</Project>
```

`Directory.Build.targets`:

```xml
<Project>
  <PropertyGroup>
    <!-- Build-time-only packages that must not flow to referencing projects. The banned-API analyzer is always private. -->
    <PaketPrivatePackages>Microsoft.EntityFrameworkCore.Design</PaketPrivatePackages>
  </PropertyGroup>
  <Import Project="$(MSBuildThisFileDirectory)paket-files/build/github.com/rtkelly-labs/foundations/dotnet/Common.targets" />
</Project>
```

Keep in the repo:

- `global.json`, which the SDK reads before MSBuild runs.
- `.globalconfig`, which `Common.props` reads from the repo root and which must exist only once.
- `.editorconfig`.

The banned list applies only to projects that reference `Microsoft.CodeAnalysis.BannedApiAnalyzers`; list it
there and in each project's `paket.references`.

The import is unconditional: a checkout that skipped `dotnet paket restore` fails at once, instead of building
without the shared settings.

### Multi-targeting

A project builds `net11.0` unless it sets `TargetFramework` or `TargetFrameworks`. To multi-target:

- Set `TargetFrameworks` in the project or a `Directory.Build.props`, such as `netstandard2.0;net10.0;net11.0`.
- List every framework in the Main group, such as `framework: net10.0, net11.0, netstandard2.0`, and record the same
  list as `target_frameworks` in `.copier/dotnet-solution.yml`. Paket restores nothing for a framework left out.
- Pass `dotnet-version: 10.0.x` to the reusable workflow so tests run on net10.0 too.

`check-conformance.cs` fails when the list, the answer and the projects disagree, or when a project sets
`TargetFrameworks` without `Common.TargetFramework.targets` in the `Build` group: `Common.props` then sets `net11.0`
itself, overriding it.

### 3. Call the reusable workflow

```yaml
jobs:
  changes:
    # ... the repo's own change detection, with an output such as `code`
  dotnet:
    needs: changes
    if: needs.changes.outputs.code == 'true'
    permissions:
      contents: read
    uses: rtkelly-labs/foundations/.github/workflows/dotnet-ci.yml@<sha>
    with:
      solution: app.slnx
      shards: >-
        [{"shard": "core", "projects": "tests/App.Core.Tests/App.Core.Tests.csproj"},
         {"shard": "app", "projects": "tests/App.Cli.Tests/App.Cli.Tests.csproj tests/App.Specs/App.Specs.csproj"}]
      test-args: --coverlet-include [App.*]* --coverlet-exclude-by-file **/Migrations/**
  ci:
    if: always()
    needs: [changes, dotnet]
    runs-on: ubuntu-latest
    permissions:
      contents: read
    steps:
      - uses: actions/checkout@<sha>
      - uses: actions/setup-dotnet@<sha>
        with:
          global-json-file: global.json
      - run: dotnet tool restore && dotnet paket restore --group Build
      - env:
          NEEDS_JSON: ${{ toJSON(needs) }}
        run: dotnet run paket-files/build/github.com/rtkelly-labs/foundations/dotnet/scripts/require-jobs-succeeded.cs
```

| Input | Default | Meaning |
| --- | --- | --- |
| `solution` | (required) | Solution to restore, analyze and format |
| `shards` | (required) | JSON array of `{shard, projects, playwright?}`. `projects` is space-separated. `playwright: true` installs Chromium after the build |
| `test-args` | `""` | Extra `dotnet test` arguments. Split on whitespace, never globbed |
| `analyze-args` | `""` | Extra arguments for the analyzer build, such as `-warnaserror` |
| `dotnet-version` | `""` | More SDKs for the test shards, one per line, such as `10.0.x` for tests that also target net10.0 |
| `timeout-minutes` | `10` | Per job |
| `foundations-path` | `paket-files/build/github.com/rtkelly-labs/foundations` | Where Paket restores the files |

The jobs report as `<caller job> / analyze`, `<caller job> / format`, `<caller job> / dotnet (<shard>)` and
`<caller job> / dotnet-coverage`. Make the aggregate `ci` job the required check, not these.

## Shipping a CLI as native binaries

The `dotnet-cli` template generates all of this for a new CLI; see [docs/templates.md](docs/templates.md).

In the CLI's csproj, set `<CliDistribution>aot</CliDistribution>` (or `r2r`), then import
`$(RepoRoot)paket-files/build/github.com/rtkelly-labs/foundations/dotnet/Common.Cli.props` below that property group.

Call the native workflow from `ci.yml`. Every pull request builds `linux-x64`; the full matrix runs on `main`, on the
nightly schedule and on pull requests labelled `native`:

```yaml
on:
  pull_request:
    types: [opened, synchronize, reopened, labeled]
  push:
    branches: [main]
  schedule:
    - cron: "0 3 * * *"
jobs:
  rids:
    runs-on: ubuntu-latest
    permissions: {}
    outputs:
      matrix: ${{ steps.pick.outputs.matrix }}
    steps:
      - id: pick
        env:
          EVENT: ${{ github.event_name }}
          NATIVE: ${{ contains(github.event.pull_request.labels.*.name, 'native') }}
          PR: '[{"rid": "linux-x64", "runner": "ubuntu-latest"}]'
          ALL: >-
            [{"rid": "linux-x64", "runner": "ubuntu-latest"}, {"rid": "linux-arm64", "runner": "ubuntu-24.04-arm"},
             {"rid": "osx-arm64", "runner": "macos-latest"}, {"rid": "win-x64", "runner": "windows-latest"}]
        run: |
          if [ "${EVENT}" = pull_request ] && [ "${NATIVE}" != true ]; then m="${PR}"; else m="${ALL}"; fi
          echo "matrix=${m}" >> "${GITHUB_OUTPUT}"
  native:
    needs: rids
    permissions:
      contents: read
    uses: rtkelly-labs/foundations/.github/workflows/dotnet-cli-native.yml@<sha>
    with:
      project: src/SampleCli/SampleCli.csproj
      rids: ${{ needs.rids.outputs.matrix }}
      specs-project: tests/SampleCli.Specs/SampleCli.Specs.csproj
      cases: matrix/cases.json
      bench: ${{ github.event_name == 'schedule' }}
```

Add `native` to the aggregate `ci` job's `needs`.

| Input | Default | Meaning |
| --- | --- | --- |
| `project` | (required) | CLI csproj |
| `rids` | (required) | JSON array of `{rid, runner}`; native AOT builds only on the RID's own OS |
| `distribution` | `aot` | `aot` or `r2r` |
| `specs-project` | `""` | Tests run against `CLI_EXECUTABLE`; on `linux-x64` they must also pass nothing against `/bin/echo` |
| `cases` | `""` | `cli-matrix.cs` case manifest; empty skips parity |
| `fixtures` | `""` | `{fixtures}`; empty means `fixtures/` next to the manifest |
| `bench` / `bench-runs` | `false` / `9` | Benchmark JIT against native, into the job summary |
| `timeout-minutes` | `30` | Per job |
| `working-directory` | `.` | Folder holding `global.json` and the project |
| `foundations-path` | `paket-files/build/github.com/rtkelly-labs/foundations` | Where Paket restores the files |

Jobs report as `<caller job> / native (<rid>)`. Each uploads `cli-<rid>` (the executable, `LICENSE`, `README.md`;
artifacts drop the executable bit) and `cli-<rid>-matrix` (`variants.json`, bench reports, metrics).

## Linting workflows

```yaml
jobs:
  workflow-lint:
    permissions:
      contents: read
    uses: rtkelly-labs/foundations/.github/workflows/workflow-lint.yml@<sha>
```

Runs `actionlint` and `zizmor`. Reusable workflows skip stacked PRs; `check-conformance.cs` enforces branch-scoped `pull_request`, SHA pins and `permissions:`.

## Checking docs

```yaml
jobs:
  docs:
    permissions:
      contents: read
    uses: rtkelly-labs/foundations/.github/workflows/docs.yml@<sha>
    with:
      foundations-ref: <sha>
```

Errors fail the job; warnings fail with `strict: true`. Configure ignores and budgets in `.docs-check.json` ([docs/repo-docs.md](docs/repo-docs.md)).

## Updating

Bump the SHA everywhere it appears, all in one pull request:

- the `uses:` refs
- the `paket.dependencies` `git` pin
- `paket.lock`, by running `dotnet paket update --group Build`
- the `@rtkelly-labs/foundations-ts` entry in each `package.json`, then `pnpm install`
- `foundations_sha` in each `.copier/*.yml`

`check-conformance.cs` fails when any two of these disagree. Dependency bots do not update Paket `git` pins.

## Licence

MIT. See [LICENSE](LICENSE).
