/**
 * Formats a value using the rules in docs/guide.md#guide.
 *
 * @example
 * ```ts
 * format(1) // "1"
 * format(2) // "2"
 * format(3) // "3"
 * format(4) // "4"
 * format(5) // "5"
 * ```
 */
export function format(value: number): string {
  // Narrow inline note line one.
  // Line two stays within the budget.
  const template = `
    // docs/missing.md
    // ======== not a banner ========
    ${value}
  `;
  // ```ts
  // const one = 1;
  // const two = 2;
  // const three = 3;
  // const four = 4;
  // const five = 5;
  // ```
  return String(value) + template; // docs/guide.md#setup
}

/** @example
 * format(1) // "1"
 * format(2) // "2"
 * format(3) // "3"
 * format(4) // "4"
 * format(5) // "5"
 */
export function formatOpeningTag(value: number): string {
  return String(value);
}

/** ```ts
 * format(1) // "1"
 * format(2) // "2"
 * format(3) // "3"
 * format(4) // "4"
 * format(5) // "5"
 * ```
 */
export function formatOpeningFence(value: number): string {
  return String(value);
}

/**
 * Formats a value using the rules in docs/guide.md#guide.
 *
 * ~~~ts
 * format(1) // "1"
 * format(2) // "2"
 * format(3) // "3"
 * format(4) // "4"
 * format(5) // "5"
 * ~~~
 */
export function formatTildeFence(value: number): string {
  return String(value);
}

/* See docs/guide.md#café for the café section. */
export function identity(value: number): number {
  return value;
}
