export function emptyBareCatch(work: () => void): void {
  try {
    work();
  } catch {
    // empty
  }
}

export function swallowToNull(work: () => string): string | null {
  try {
    return work();
  } catch {
    return null;
  }
}

export function swallowToFalse(work: () => boolean): boolean {
  try {
    return work();
  } catch {
    return false;
  }
}

export function swallowToEmptyArray(work: () => string[]): string[] {
  try {
    return work();
  } catch {
    return [];
  }
}

export function swallowToEmptyString(work: () => string): string {
  try {
    return work();
  } catch {
    return '';
  }
}

export function unusedErrorVariable(work: () => string): string | null {
  try {
    return work();
  } catch (_err) {
    return null;
  }
}

export function voidDiscardError(work: () => string): string | null {
  try {
    return work();
  } catch (err) {
    void err;
    return null;
  }
}

export function throwOnlyInsideNestedArrow(work: () => string): () => never {
  try {
    work();
    return () => {
      throw new Error('unreachable');
    };
  } catch {
    return () => {
      throw new Error('deferred');
    };
  }
}

export function throwOnlyInsideNestedCatch(work: () => string, cleanup: () => void): string | null {
  try {
    return work();
  } catch {
    try {
      cleanup();
    } catch (inner) {
      throw inner;
    }
    return null;
  }
}
