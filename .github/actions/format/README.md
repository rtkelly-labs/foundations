# Formatting tracked files

Add this step after checkout in an existing lint job on a runner with Node.js 22+ and npm.
Use the same full commit SHA as the rest of Foundations.

```yaml
- uses: rtkelly-labs/foundations/.github/actions/format@<sha>
```

Run from the repository root after restoring Foundations. For a Node project, set `tool` to
`.github/actions/format` inside a checkout of Foundations at the same commit used by CI.
Replace `--check` with `--write` to fix files locally.

```sh
tool=paket-files/build/github.com/rtkelly-labs/foundations/.github/actions/format
npm ci --prefix "$tool" --ignore-scripts --no-audit --no-fund
node "$tool/format.mjs" --check
```

The action checks working copies of files listed by Git, including nested workspaces. It skips symlinks,
untracked files, `pnpm-lock.yaml`, `package-lock.json` and `npm-shrinkwrap.json`.

- JSON uses two spaces and one entry per line with `jsonc-parser`. Comments and trailing commas are allowed
  in `.jsonc`, TypeScript and JavaScript project configs and VS Code settings. Other JSON must be strict.
- YAML (`.yml` and `.yaml`) uses Prettier with two spaces. Invalid JSON or YAML and changes to parsed values
  fail the check.
- Markdown, plain text, XML, SVG, MSBuild projects and imports, solutions, editor and Git config,
  `LICENSE`, `paket.dependencies` and `paket.references` use LF and a final newline. Tables, code blocks
  and significant spaces are left alone.
- JavaScript, TypeScript, JSX, TSX, CSS, HTML and TOML get the same newline checks only.
  Keep language-specific checks such as ESLint and `dotnet format`.

Set `-repo-format` in `.gitattributes` for generated files or fixtures whose exact bytes matter.

```gitattributes
tests/fixtures/** -repo-format
*.baseline.json -repo-format
```
