export type StepOutcome =
  | { readonly ok: true; readonly value: string }
  | { readonly ok: false; readonly error: string };

export function rethrowCaught(work: () => string): string {
  try {
    return work();
  } catch (err) {
    throw err;
  }
}

export function throwReplacement(work: () => string): string {
  try {
    return work();
  } catch {
    throw new Error('operation failed');
  }
}

export function logAndFallback(work: () => string, log: (error: unknown) => void): string | null {
  try {
    return work();
  } catch (err) {
    log(err);
    return null;
  }
}

export function typedError(work: () => string): StepOutcome {
  try {
    return { ok: true, value: work() };
  } catch (err) {
    const message = err instanceof Error ? err.message : String(err);
    return { ok: false, error: message };
  }
}

export function destructuredError(work: () => string): StepOutcome {
  try {
    return { ok: true, value: work() };
  } catch (err) {
    const { message } = err instanceof Error ? err : { message: String(err) };
    return { ok: false, error: message };
  }
}

export function suppressedBestEffortCleanup(cleanup: () => void): void {
  try {
    cleanup();
    // eslint-disable-next-line foundations/no-silent-catch -- best-effort cleanup
  } catch {
    // intentionally ignored
  }
}
