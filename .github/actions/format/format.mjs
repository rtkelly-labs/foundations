import { execFileSync } from "node:child_process";
import { lstatSync, readFileSync, writeFileSync } from "node:fs";
import { isDeepStrictEqual, TextDecoder } from "node:util";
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

async function layout(path, text) {
  const input = text.replace(/^\uFEFF/, "");
  const json = /\.json$/i.test(path);
  if (json || /\.ya?ml$/i.test(path)) {
    const parse = json ? JSON.parse : yamlValues;
    const before = parse(input);
    const output = await format(input, {
      parser: json ? "json-stringify" : "yaml",
      printWidth: 116,
      embeddedLanguageFormatting: "off",
    });
    if (!isDeepStrictEqual(before, parse(output))) throw new Error("Formatting would change a value");
    return output;
  }

  // Preserve Markdown hard breaks and whitespace inside MSBuild tasks.
  return text.replace(/\r\n?/g, "\n").replace(/([^\n])$/, "$1\n");
}

const structured = /\.(json|ya?ml)$/i;
const textFiles =
  /\.(mdx?|txt|xml|svg|[cf]sproj|vbproj|props|targets|slnx|editorconfig|globalconfig|gitignore|gitattributes)$/i;
const namedFiles = /(^|\/)(LICENSE|paket\.(dependencies|references))$/;
const paths = execFileSync("git", ["ls-files", "-z", "--", ":(exclude,attr:-repo-format)**"], {
  encoding: "utf8",
  maxBuffer: 64 * 1024 * 1024,
}).split("\0");
const utf8 = new TextDecoder("utf-8", { fatal: true, ignoreBOM: true });
for (const path of paths) {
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
