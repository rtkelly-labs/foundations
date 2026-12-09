import { describe, expect, it } from 'vitest';

describe('[[ project_name ]] starter', () => {
  it('verifies starter test wiring with Diffra Guardrails markers', () => {
    // Arrange
    const expected = '[[ project_name ]]';

    // Act
    const actual = expected.trim();

    // Assert
    expect(actual, 'Starter identity must preserve the configured project name.').toBe(expected);
  });
});
