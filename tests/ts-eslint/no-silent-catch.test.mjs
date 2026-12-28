import assert from 'node:assert/strict';
import path from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import { ESLint } from 'eslint';
import { createBaseConfig } from '@rtkelly-labs/foundations-ts/eslint';

const testsDir = path.dirname(fileURLToPath(import.meta.url));
const fixturesDir = path.join(testsDir, 'fixtures');

function createLinter() {
  return new ESLint({
    cwd: testsDir,
    overrideConfigFile: true,
    overrideConfig: createBaseConfig({
      files: ['fixtures/**/*.ts'],
    }),
  });
}

test('createBaseConfig allows valid catch patterns with zero warnings or errors', async () => {
  const eslint = createLinter();
  const results = await eslint.lintFiles([path.join(fixturesDir, 'good.ts')]);
  assert.equal(results.length, 1);

  const [result] = results;
  assert.deepEqual(
    result.messages,
    [],
    `Expected good.ts to have no lint issues, got:\n${result.messages
      .map((m) => `  line ${m.line}: [${m.ruleId}] ${m.message}`)
      .join('\n')}`,
  );
});

test('createBaseConfig reports foundations/no-silent-catch on every silent catch fixture', async () => {
  const eslint = createLinter();
  const results = await eslint.lintFiles([path.join(fixturesDir, 'bad.ts')]);
  assert.equal(results.length, 1);

  const [result] = results;
  const silentCatchMessages = result.messages.filter(
    (message) => message.ruleId === 'foundations/no-silent-catch',
  );

  // bad.ts contains 9 distinct silent catch functions.
  assert.equal(
    silentCatchMessages.length,
    9,
    `Expected 9 foundations/no-silent-catch errors, got ${silentCatchMessages.length}:\n${result.messages
      .map((m) => `  line ${m.line}: [${m.ruleId}] ${m.message}`)
      .join('\n')}`,
  );

  for (const message of silentCatchMessages) {
    assert.equal(message.severity, 2, 'foundations/no-silent-catch must report at error severity');
    assert.match(message.message, /without rethrowing or observing the caught error/);
  }
});

test('foundations/no-silent-catch checks destructuring and shadowed bindings accurately', async () => {
  const eslint = createLinter();

  const validDestructured = await eslint.lintText(
    `export function run(work: () => void, log: (m: string) => void): void {
      try { work(); } catch ({ message }) { log(String(message)); }
    }`,
    { filePath: path.join(fixturesDir, 'inline-valid.ts') },
  );
  assert.deepEqual(
    validDestructured[0].messages.filter((m) => m.ruleId === 'foundations/no-silent-catch'),
    [],
  );

  const shadowedBinding = await eslint.lintText(
    `export function run(work: () => void, log: (n: number) => void): null {
      try { work(); } catch (err) { const inner = (err: number) => log(err); inner(1); return null; }
    }`,
    { filePath: path.join(fixturesDir, 'inline-shadowed.ts') },
  );
  const shadowedErrors = shadowedBinding[0].messages.filter(
    (m) => m.ruleId === 'foundations/no-silent-catch',
  );
  assert.equal(shadowedErrors.length, 1);

  const writeOnlyBinding = await eslint.lintText(
    `export function run(work: () => void): null {
      try { work(); } catch (err) { err = new Error('ignored'); return null; }
    }`,
    { filePath: path.join(fixturesDir, 'inline-write-only.ts') },
  );
  const writeOnlyErrors = writeOnlyBinding[0].messages.filter(
    (m) => m.ruleId === 'foundations/no-silent-catch',
  );
  assert.equal(writeOnlyErrors.length, 1);
});
