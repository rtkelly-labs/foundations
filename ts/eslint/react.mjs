import jsxA11y from 'eslint-plugin-jsx-a11y';
import reactHooks from 'eslint-plugin-react-hooks';
import { createBaseConfig } from './base.mjs';

/**
 * Shared React + TypeScript UI ESLint flat config baseline:
 * typescript-eslint recommended + react-hooks + jsx-a11y at zero warnings.
 *
 * @param {{ ignores?: string[], files?: string[], extra?: import('typescript-eslint').ConfigArray }} [options]
 */
export function createReactConfig(options = {}) {
  const {
    ignores = ['dist/**', 'build/**', 'out/**', '.next/**', 'temp/**', 'coverage/**', 'node_modules/**', 'next-env.d.ts'],
    files = ['src/**/*.{ts,tsx}', 'tests/**/*.{ts,tsx}', 'scripts/**/*.{ts,mjs}'],
    extra = [],
  } = options;

  return createBaseConfig({
    ignores,
    files,
    extra: [
      {
        files,
        plugins: {
          'react-hooks': reactHooks,
          'jsx-a11y': jsxA11y,
        },
        languageOptions: {
          parserOptions: {
            ecmaFeatures: { jsx: true },
          },
        },
        rules: {
          ...reactHooks.configs.recommended.rules,
          ...jsxA11y.flatConfigs.recommended.rules,
        },
      },
      ...extra,
    ],
  });
}

export default createReactConfig;
