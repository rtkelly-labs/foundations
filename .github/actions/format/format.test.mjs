import assert from "node:assert/strict";
import { execFileSync, spawnSync } from "node:child_process";
import { mkdirSync, mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { test } from "node:test";
import { fileURLToPath } from "node:url";

const script = fileURLToPath(new URL("./format.mjs", import.meta.url));

function checkout(t, files) {
  mkdirSync("temp", { recursive: true });
  const cwd = mkdtempSync("temp/format-");
  t.after(() => rmSync(cwd, { recursive: true, force: true }));
  const git = (...args) => execFileSync("git", args, { cwd });
  git("init", "-q");
  for (const [path, data] of Object.entries(files)) writeFileSync(join(cwd, path), data);
  git("add", "-f", ".");
  return {
    cwd,
    read: (path) => readFileSync(join(cwd, path), "utf8"),
    run(mode, expected) {
      const result = spawnSync(process.execPath, [script, mode], { cwd, encoding: "utf8" });
      assert.equal(result.status, expected, result.stderr);
      return result.stderr;
    },
  };
}

test("check reports drift without writing and write converges in one pass", (t) => {
  const files = {
    "my data.json": '{"z":[123456789012345678901,{},[]],"a":"\\u003c"}\r\n',
    "ci.yml": "on:\n  push:\n    branches: [ main ]\n",
    "action.yaml": "run: |\n  echo '${{ github.ref }}'\n  echo done\n",
    "notes.md": "hard break  \r\nnext",
    "app.csproj": "<Project />",
  };
  const { read, run } = checkout(t, files);
  assert.match(run("--check", 1), /my data\.json/);
  for (const [path, data] of Object.entries(files)) assert.equal(read(path), data);
  run("--write", 0);
  assert.equal(
    read("my data.json"),
    '{\n  "z": [\n    123456789012345678901,\n    {},\n    []\n  ],\n  "a": "\\u003c"\n}\n',
  );
  assert.equal(read("ci.yml"), "on:\n  push:\n    branches: [main]\n");
  assert.equal(read("action.yaml"), files["action.yaml"]);
  assert.equal(read("notes.md"), "hard break  \nnext\n");
  assert.equal(read("app.csproj"), "<Project />\n");
  run("--check", 0);
});

test("skips untracked, excluded and linked files", (t) => {
  const { cwd, run, read } = checkout(t, { ".gitattributes": "*.case.yaml -repo-format\n", "bad.case.yaml": "[" });
  writeFileSync(join(cwd, "local.json"), "{}");
  symlinkSync("local.json", join(cwd, "link.json"));
  execFileSync("git", ["add", "link.json"], { cwd });
  run("--write", 0);
  assert.equal(read("local.json"), "{}");
  assert.equal(read("bad.case.yaml"), "[");
});

test("preserves TypeScript config comments and skips workspace lockfiles", (t) => {
  const { run, read } = checkout(t, {
    "tsconfig.build.json": '{\n// build only\n"include":["src"],\n}',
    "pnpm-lock.yaml": "lockfileVersion: '9.0'\n",
    "package-lock.json": "{}",
    "index.tsx": "export const App = () => <div />;\r\n",
  });
  run("--write", 0);
  assert.equal(read("tsconfig.build.json"), '{\n  // build only\n  "include": [\n    "src"\n  ],\n}\n');
  assert.equal(read("pnpm-lock.yaml"), "lockfileVersion: '9.0'\n");
  assert.equal(read("package-lock.json"), "{}");
  assert.equal(read("index.tsx"), "export const App = () => <div />;\n");
  run("--check", 0);
});

test("invalid documents are reported and preserved", (t) => {
  const { run, read } = checkout(t, { "bad.json": "[1,]", "bad.yaml": "missing: [" });
  for (const mode of ["--check", "--write"]) {
    const errors = run(mode, 1);
    assert.match(errors, /bad\.json/);
    assert.match(errors, /bad\.yaml/);
    assert.equal(read("bad.json"), "[1,]");
    assert.equal(read("bad.yaml"), "missing: [");
  }
});
