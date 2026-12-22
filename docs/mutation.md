# Mutation testing

Coverage says a line ran. A killed mutant says a test noticed when the line changed. The mutation workflow measures
the second with Stryker.NET, in runs small enough to finish.

## Adding it to a repository

Describe the code in `mutation.json` at the repository root:

```json
{
  "projects": [
    {
      "name": "core",
      "project": "src/App.Core/App.Core.csproj",
      "tests": "tests/App.Core.Tests",
      "exclude": ["Migrations/**/*.cs"],
      "areas": { "parsing": ["Parsing/**/*.cs"], "pricing": ["Pricing/**/*.cs"] }
    }
  ]
}
```

Globs are relative to the project's folder. Files no area names form the area `rest`, so a new folder is mutated
before anyone lists it. The test folder holds `stryker-config.json`; set `"test-runner": "mtp"` and
`"break-on-initial-test-failure": true` there. The second stops a red suite from producing a score.

Call the workflow from a file of its own:

```yaml
on:
  pull_request:
  schedule:
    - cron: "17 2 * * 6"
permissions: {}
jobs:
  mutation:
    permissions:
      contents: read
    uses: rtkelly-labs/foundations/.github/workflows/mutation.yml@<sha>
    with:
      foundations-ref: <sha>
```

A pull request mutates only the lines it changes. A schedule takes `count` areas, chosen by the week, so the whole
repository comes round without keeping state. `mode: area` with `area: core/parsing` runs one by hand. The workflow
lists every input.

Do not make it a required check. It says where the tests are weak; whether that matters is for the reviewer.

## Reading the report

Read the survivors, not the score. The report lists them cheapest first:

1. Lines no test reaches. Test them, or delete them.
2. Whole blocks that can be removed while every test passes.
3. Single changes that tests run and do not notice. Assert on the result, or decide it does not matter. Some mutants
   behave exactly like the original, and no test can kill those.

`Gap` is the share of mutants the tests reach but do not catch: the part line coverage cannot show.

Survivors never fail the run. It fails when it did not test what it planned to: a run crashed or timed out, an
area's globs matched nothing, or Stryker dropped a mutant inside the changed lines.

Each area also gets a Diffra metrics payload, `payload-<project>-<area>.json`, in the `mutation-report` artifact.

A mutant must lie wholly inside the changed lines to count, so removing a line, or changing part of a statement that
spans several, may go unmeasured until the area's turn comes.

## Projects that build differently under Stryker

The workflow sets `MutationRun=true`, which MSBuild reads as a property. Use it when Stryker, which compiles the
mutants itself, cannot run one of a project's source generators.

## Before deleting a test

A test that kills nothing alone is a candidate, not a verdict. Read what it asserts, look for behaviour the mutation
tool cannot reach, delete one test at a time, and run the area again after each.

## Finding unsteady tests

`test-diagnose.cs` runs built xUnit v3 projects as they are, then in two other orders, in two time zones, in a Turkish
locale and with every core busy. With `faketime` installed it also moves the clock to a year's end and a leap day.

```sh
dotnet build -c Release
dotnet run dotnet/scripts/test-diagnose.cs -- tests/App.Tests/bin/Release/net11.0/App.Tests.dll
```

It names each test whose result changed, with the condition that changed it, and lists the slowest. A clean result is
evidence, not proof: a race may need many tries to show.
