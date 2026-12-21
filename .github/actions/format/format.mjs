import { execFileSync } from "node:child_process";
import { lstatSync, readFileSync, writeFileSync } from "node:fs";
import { isDeepStrictEqual, TextDecoder } from "node:util";
import * as jsonc from "jsonc-parser";
import { format } from "prettier";
import { parseAllDocuments } from "yaml";

const mode = process.argv[2];
if (process.argv.length !== 3 || !["--check", "--write"].includes(mode)) {
  console.error("Usage: node format.mjs --check|--write");
  process.exit(2);
}

function yamlValues(text) {
  return parseAllDocuments(text, { intAsBigInt: true }).map((doc) => {
    if (doc.errors.length) throw doc.errors[0];
    return doc.toJS({ mapAsMap: true });
  });
}

function jsoncValue(text) {
  const errors = [];
  const value = jsonc.parse(text, errors, { allowTrailingComma: true });
  if (errors.length) throw new Error(`${jsonc.printParseErrorCode(errors[0].error)} at offset ${errors[0].offset}`);
  return value;
}

async function layout(path, text) {
  const input = text.replace(/\r\n?/g, "\n");
  if (!structured.test(path)) return input.replace(/([^\n])$/, "$1\n");

  const source = input.replace(/^\uFEFF/, "");
  const yaml = /\.ya?ml$/i.test(path);
  const parse = yaml ? yamlValues : commentedJson.test(path) ? jsoncValue : JSON.parse;
  const before = parse(source);
  const output = yaml
    ? await format(source, { parser: "yaml", printWidth: 116, embeddedLanguageFormatting: "off" })
    : jsonc.applyEdits(
        source,
        jsonc.format(source, undefined, { insertSpaces: true, tabSize: 2, eol: "\n", insertFinalNewline: true }),
      );
  if (!isDeepStrictEqual(before, parse(output))) throw new Error("Formatting would change a value");
  return output;
}

const structured = /\.(jsonc?|ya?ml)$/i;
const commentedJson = /\.jsonc$|(^|\/)([jt]sconfig(\.[^/]+)?|\.vscode\/[^/]+)\.json$/i;
const lockfile = /(^|\/)(pnpm-lock\.yaml|package-lock\.json|npm-shrinkwrap\.json)$/;
const textFiles =
  /\.(mdx?|txt|xml|svg|[cf]sproj|vbproj|props|targets|slnx|editorconfig|globalconfig|gitignore|gitattributes|[cm]?[jt]sx?|css|html|toml)$/i;
const namedFiles = /(^|\/)(LICENSE|paket\.(dependencies|references))$/;
const paths = execFileSync("git", ["ls-files", "-z", "--", ":(exclude,attr:-repo-format)**"], {
  encoding: "utf8",
  maxBuffer: 64 * 1024 * 1024,
}).split("\0");
const utf8 = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true });
for (const path of paths) {
  if (lockfile.test(path)) continue;
  if (!structured.test(path) && !textFiles.test(path) && !namedFiles.test(path)) continue;
  if (!lstatSync(path, { throwIfNoEntry: false })?.isFile()) continue;
  try {
    const input = utf8.decode(readFileSync(path));
    const output = await layout(path, input);
    if (input === output) continue;
    if (mode === "--write") {
      writeFileSync(path, output);
      console.log(`Formatted ${path}`);
    } else {
      console.error(`${path}: run the repository formatter with --write`);
      process.exitCode = 1;
    }
  } catch (error) {
    console.error(`${path}: ${error.message}`);
    process.exitCode = 1;
  }
}
