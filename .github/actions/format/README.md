# Formatting tracked files

Add this step after checkout in an existing lint job on a runner with Node.js 22+ and npm.
Use the same full commit SHA as the rest of Foundations.

```yaml
- uses: rtkelly-labs/foundations/.github/actions/format@<sha>
```

Run from the repository root after restoring Foundations. Replace `--check` with `--write` to fix files locally.

```sh
tool=paket-files/build/github.com/rtkelly-labs/foundations/.github/actions/format
npm ci --prefix "$tool" --ignore-scripts --no-audit --no-fund
node "$tool/format.mjs" --check
```

The action checks the working copies of files listed by Git. It skips symlinks and untracked files.

- JSON uses two spaces and one entry per line. YAML (`.yml` and `.yaml`) uses the same indentation.
  Both use a pinned version of Prettier. Invalid input or a change in parsed values fails the check.
- Markdown, plain text, XML, SVG, MSBuild projects and imports, solutions, editor and Git config,
  `LICENSE`, `paket.dependencies` and `paket.references` use LF and a final newline. Tables, code blocks
  and significant spaces are left alone.
- Language formatters such as `dotnet format` continue to own source code.

Set `-repo-format` in `.gitattributes` for generated files or fixtures whose exact bytes matter.

```gitattributes
tests/fixtures/** -repo-format
package-lock.json -repo-format
```
