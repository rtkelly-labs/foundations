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
  return String(value) + template;
}
