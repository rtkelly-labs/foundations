# foundations

Shared build and CI tooling, consumed by pinned commit SHA: C# files through Paket `github` dependencies, and the
reusable workflow through `uses:`. README.md is the consumer contract.

- Everything here is public. Keep it generic, and never name a consuming repo, a person, an email address or private data.
- A change here reaches consumers only when they bump their pin, so keep changes backward compatible or say in the PR how a consumer migrates.
- Never add a root `paket.dependencies`. Paket follows a remote repo's dependencies file transitively into every consumer.
- `tests/docs/good` and `tests/docs/bad` are fixtures for the docs check; extend them when you add a rule.
- Paths under `templates/*` may use `[[ answers ]]` but never `[% blocks %]` or a `.jinja` suffix. Put conditions in the template's `questions.yml` `_exclude`; CI enforces it.
- Question keys are unique across `copier.yml` and every `templates/*/questions.yml`, and only list settings such as `_exclude` may appear in a `questions.yml`. CI enforces it.
- `tests/consumer` is a synthetic consumer. CI builds it with the shared settings and runs the scripts against its reports. Extend it when you change `dotnet/`.
- Pin every external GitHub Action to a full commit SHA. In workflow `run:` steps, pass inputs through `env:`, never by interpolating them.
- Changes go through PRs with Conventional Commits titles. Squash merge, delete branches, and keep history linear.
- Scratch files and worktrees belong in root `temp/` or `.worktrees/`. Keep a gitignored root TODO.md.

Validate locally from `tests/consumer`:

```sh
dotnet build src/Smoke -c Release
dotnet run ../../dotnet/scripts/coverage-floor.cs -- coverage/coverage.a.json coverage/coverage.b.json
```
