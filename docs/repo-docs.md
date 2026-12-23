# Repository docs

A repository's docs say what is true now: what the project is, how to use it, how it is built, and the decisions
that shaped it. How the work gets done (plans, progress, roadmaps, options still being weighed) lives outside the
repository, with whoever is doing the work. `dotnet/scripts/docs-check.cs` checks the rules marked with a rule id.

## What a repository holds

| File | Job | Budget (words) |
| --- | --- | --- |
| `README.md` | The front door: what it is, how to install or run it, where the docs are | 800 |
| `AGENTS.md` | Commands and rules for agents and contributors. `CLAUDE.md`, if present, only points here | 800 |
| `CONTEXT.md` | Optional glossary: one table of terms and what each means here | 1000 |
| `docs/target-architecture.md` | Optional: the end state, its parts and the seams between them | 1500 |
| `docs/adr/NNNN-slug.md` | One decision that was made: context, decision, consequences | 1000 |
| `docs/<topic>.md` | A guide to what `--help` or the code cannot say on its own | 2000 |
| `CHANGELOG.md`, `CONTRIBUTING.md`, `SECURITY.md`, `CODE_OF_CONDUCT.md` | The usual community files | none |

A budget breached is a warning (DC004). Split a long guide by task, or cut what the code, `--help` or git history
already says. A repository can change a budget in `.docs-check.json` when a file has a reason to be longer.
`README.md` must open with a single-paragraph hook of at most 200 words directly under `# Title` so humans and
indexers can grasp what the project is for at a glance (DC014).

## What stays out

- **Plans and roadmaps** (DC005): `PLAN.md`, `ROADMAP.md`, `TODO.md`, `GAPS.md`, `docs/plans/`, `*-roadmap.md`.
  The end state belongs in `docs/target-architecture.md`; the order and the timing do not belong in the repository.
- **Plan headings** (DC003): Next steps, TODO, Future work, Roadmap, Phase N, Milestones, Open questions, a bare Plan or Progress,
  Backlog. A doc describes what is; when something is not built yet, say that in one line where it matters.
- **History.** How a thing was built, what was tried first, which agent did what: git and the PR record it.
- **Undecided comparisons.** When a comparison ends in a decision, the ADR keeps the options that were weighed.
- **Private material.** Nothing that names a private repository, a person's details or internal notes (DC006 with
  a `forbid` list).

## Links

- A relative link may not leave the repository (DC001). Link another repository by its `https://` URL.
- A relative link must point at a file that exists (DC002). Links starting with `/` are treated as site routes and
  not checked.
- A `#heading` anchor in a relative Markdown link or C# comment must match a heading in the target file (DC009).
- Public repositories never link to private ones.

## Code comments

Code expresses what happens; short examples (C# `<code>...</code>` Proofmark claims, JSDoc `@example` blocks) show
behaviour; deep design rationale lives in `docs/`. Applies to tracked `src/**/*.cs` and `src/**/*.{ts,tsx,js,jsx}`.

- Keep doc-comment prose (C# `<summary>`/`<remarks>`, JSDoc summary) to a narrow paragraph of at most 4 lines and
  inline `//` runs to at most 3 lines (DC011). `<code>`, `<example>`, `@example` and fenced blocks are exempt.
- Any `docs/<topic>.md` link in a code comment must exist in the repository (DC012) and include a `#heading` anchor to
  narrow context (DC010) that matches a heading in the target file (DC009).
- Avoid ASCII divider banners (`// ====`, `// ----`) and placeholder or default-template doc summaries (`TODO`, `TBD`,
  `Initializes a new instance of ...`) (DC013).
- Configure `comments` (`include`, `maxDocProseLines`, `maxInlineLines`, `requireHeadingAnchor`) in `.docs-check.json`.

## Issues and pull requests

- An issue states an outcome and the checks that show it is done. Keep it short; the plan is not part of it.
- A pull request says what changed, how it was verified, and which ADR records a decision it makes.

## Decisions

An ADR is written when a decision is made, not while it is explored. It is never rewritten; a later ADR supersedes
it. Its status is `Accepted`, `Superseded by NNNN` or `Deprecated`.

## Running the check

```sh
dotnet run <foundations>/dotnet/scripts/docs-check.cs -- [<root>] [--strict] [--github]
```

Errors fail the run; warnings fail it only with `--strict`. A repository can adopt the check with warnings first
and turn on `--strict` once it is clean. `.docs-check.json` at the root can `ignore` paths (vendored specs,
recorded test fixtures), change `budgets`, and `forbid` text.
