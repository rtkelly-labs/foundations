# FND001: Ban silent exception swallowing

`FND001` prevents C# and TypeScript `catch` blocks from swallowing runtime exceptions and returning sentinels
(`null`, `default`, `false`, `0`, `""`, `[]`) or falling through without observing the failure.

This rule is prototyped in `foundations` (C# Roslyn analyzer in `dotnet/analyzers/Foundations.Analyzers/` and
TypeScript ESLint twin `foundations/no-silent-catch` in `ts/eslint/no-silent-catch.mjs`) so its contract and
fixtures can graduate cleanly into `Diffra.Guardrails` once `Diffra.Guardrails` expands into production-code
guardrails.

## Rule contract

- **Diagnostic ID (C#):** `FND001` (default severity `Warning`; build error under `TreatWarningsAsErrors=true` in
  `dotnet/Common.props`).
- **ESLint rule (TypeScript):** `foundations/no-silent-catch` (severity `error`, enabled by `ts/eslint/base.mjs`
  and inherited by `ts/eslint/react.mjs`).

A `catch` block is allowed only when it satisfies at least one of the following:

1. **Rethrows directly** (`throw;` or `throw new ...` directly in the catch body; throws inside nested lambdas,
   local functions, or nested `catch` clauses do not count).
2. **Observes the caught exception** by binding an identifier and reading it in the catch body (logging,
   telemetry, or constructing a typed error carrying the failure). Referencing the variable only in a C# `when`
   filter, discarding it (`_ = ex;` / `void err;`), or using `nameof(ex)` does not count.

All other `catch` blocks—empty blocks or blocks that return fallback values without rethrowing or observing the
caught exception—are reported.

## Localized suppression

For rare best-effort cleanup where ignoring a specific failure is intentional, suppress locally with a reason:

```csharp
try
{
    DeleteTempFile(path);
}
#pragma warning disable FND001 // best-effort cleanup of temp file
catch (IOException)
{
}
#pragma warning restore FND001
```

```ts
try {
  cleanup();
  // eslint-disable-next-line foundations/no-silent-catch -- best-effort cleanup
} catch {
  // intentionally ignored
}
```
