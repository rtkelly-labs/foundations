import tseslint from 'typescript-eslint';

/**
 * Shared strict TypeScript ESLint flat config baseline.
 * Consumers run `eslint --max-warnings 0 .` and may pass extra ignores or rule blocks.
 *
 * @param {{ ignores?: string[], files?: string[], extra?: import('typescript-eslint').ConfigArray }} [options]
 */
export function createBaseConfig(options = {}) {
  const {
    ignores = ['dist/**', 'build/**', 'out/**', '.next/**', 'temp/**', 'coverage/**', 'node_modules/**'],
    files = ['src/**/*.{ts,tsx}', 'tests/**/*.{ts,tsx}', 'scripts/**/*.{ts,mjs}'],
    extra = [],
  } = options;

  return tseslint.config(
    { ignores },
    {
      files,
      extends: [tseslint.configs.recommended],
    },
    ...extra,
  );
}

export default createBaseConfig;
