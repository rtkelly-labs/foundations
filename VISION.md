# Vision

`foundations` is the shared engineering baseline and conformance system for repositories in the ecosystem. Its
purpose is to eliminate rebuilding the same build configuration, static analysis, CI pipelines, and starter
scaffolding in every new or existing repository — and to keep repositories aligned as that baseline evolves.

## Purpose

Every repository should start with the same quality bar and stay aligned with it over time, without copy-pasting
infrastructure by hand. `foundations` provides that through three complementary mechanisms:

1. **Shared baselines and workflows (live-updated).** Build settings, static analysis and lint presets, helper
   scripts, and reusable CI and release workflows that repositories consume by pinned reference. Improvements land
   here once and roll out to consumers through an explicit pin update.
2. **Interactive, updatable templates.** Guided CLI templates (via Copier) that stamp out the root files a build
   system cannot import directly, record each repository's declared choices, wire up the pinned shared baseline,
   and merge upstream template improvements cleanly as standards evolve.
3. **Conformance verification.** Machine-checkable invariants ensuring consuming repositories stay aligned with
   their declared template choices, pinned baseline, and required tooling rather than drifting over time.

## Scope

`foundations` covers the core language stacks used across the ecosystem:

- **.NET:** Shared MSBuild settings, analyzer and banned-API baselines, helper scripts, reusable CI and release
  workflows, and starter templates for common project shapes. **Paket is a required tool for .NET repositories**;
  it owns dependency resolution and vendors the shared build files from a pinned commit.
- **TypeScript UI:** Shared TypeScript and linting baselines, reusable CI and release workflows, and starter
  templates for UI applications and packages.

## Boundaries

`foundations` owns how a repository is structured, built, linted, tested, and released. It deliberately leaves
adjacent concerns to dedicated tools and wires them in rather than duplicating them:

- **Test-structure guardrails and evidence:** Rules governing test structure, edit-time agent hooks, and baseline
  ratchets belong in dedicated guardrail tooling. `foundations` integrates those tools
  into its reusable workflows and starter templates so new repositories inherit them by default.
- **Repository governance:** Account-level policies, rulesets, community health files, and cross-repository drift
  management live outside `foundations`.

## Principles

- **Ban, don't advise.** The baseline takes features away rather than recommending against them:
  warnings are errors, analyzers are on, and APIs with a better replacement are banned outright. As
  Mark Seemann puts it in [Less is more: language features](https://blog.ploeh.dk/2015/04/13/less-is-more-language-features/),
  removing the right feature does not stop you writing valid programs; it stops you writing some
  invalid ones. This matters more when agents write the code: an agent takes whatever path a
  repository allows, so the baseline makes the ideal path the only one that builds.
- **Shared rules here, project rules at home.** `foundations` holds the constraints that are the same
  in every repository. A repository adds the ones specific to its own domain (its own banned
  symbols, analyzer severities, architecture tests). A rule moves here once a second repository
  needs it.
- **Pinned, never implicit.** Consumers pin an exact commit or version so builds stay reproducible and upgrades are
  deliberate.
- **Generic and public.** Everything here is reusable across repositories and carries no repo-specific or private
  details.
- **Verified as consumed.** Every shared baseline, workflow, and template is exercised against synthetic consumers
  in this repository's CI before it reaches downstream repos.
