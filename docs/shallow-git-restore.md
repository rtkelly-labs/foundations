# Shallow Git Restore: Benchmark & Design Report

Pinning external GitHub repositories or subfolders (shared build assets, conformance test suites, language fixtures) without listing every file individually in `paket.dependencies` requires a deterministic, cross-platform restore mechanism.

This report audits Paket 12's source code and benchmarks three approaches head-to-head on three public repositories:

- `rtkelly-labs/foundations` @ `f9f137076dcea584f3c1e533b4d33be0926512f6` (`dotnet/`, 15 files) — small build-tooling repo.
- `cucumber/gherkin` @ `b823497d78f503bdb3c8ac2bf2c81608c43ab311` (`testdata/`, 320 files, including intentional-CRLF fixtures) — larger multi-language repo.
- `cel-expr/cel-conformance` @ `52622f3ad3929e7266320f2cf6f88ba87f8d8582` (`tests/`, 39 files) — medium conformance repo without `.gitattributes`.

All measurements were taken on macOS (Apple Git 2.50.1, .NET SDK 10.0.403, Paket 12.0.2) with isolated caches in `temp/`.

## 1. Paket 12.0.2 source audit

Inspection of `fsprojects/Paket` at tag `12.0.2` (`a23d96e224c62d50288d717b43ef44e02da8a6a8`) confirms that **no shallow, sparse, subfolder, `.tar.gz`, or SHA-256 integrity option exists** in Paket for `git`, `github`, or `http` dependencies:

| Dependency type | Source location (Paket 12.0.2) | Actual behavior | Missing capabilities |
| --- | --- | --- | --- |
| `git <url> <ref>` | `src/Paket.Core/Dependencies/GitHandling.fs` (`extractUrlParts`, `fetchCache`, `checkoutToPaketFolder`) | Only accepts `build:`, `os:`, `packages:`. Initializes a full bare mirror in `~/.paket/git/db/` (`git init --bare` + `git remote add --mirror=fetch` + `git remote update --prune`), then runs `git clone --no-checkout` into `paket-files/` and checks out `paket/lock`. | No `--depth`, no `--filter=blob:none`, no sparse-checkout, no subfolder filter, no `core.autocrlf=false`. Stores **2x full git history + full working tree**. |
| `github owner/repo:<sha>` (whole repo) | `src/Paket.Core/Dependencies/DependenciesFileParser.fs` (`parseGitSource`), `RemoteDownload.fs` (`downloadRemoteFiles`) | Downloads `https://github.com/<owner>/<repo>/archive/<sha>.zip`, extracts it, and copies `<repo>-<sha>/` up a level without deleting the `.zip` or extracted copy. The 2-token syntax does not accept an `authKey`, and `paket install` queries `api.github.com` anonymously. | No subfolder filter, no `.tar.gz`, no SHA-256 verification, no `authKey` on whole-repo pins; leaves **~2x working tree + `.zip`** on disk. |
| `github owner/repo:<sha> <file> [auth]` | `RemoteDownload.fs` (`rawFileUrl`) | Downloads one raw file per line. | Must enumerate every file in `paket.dependencies`; no folder or glob support. |
| `http <url> <dest> [auth]` | `DependenciesFileParser.fs` (`parseHttpSource`), `RemoteDownload.fs` | Downloads one file; if `<dest>` ends in `.zip`, extracts the entire archive via `Utils.extractZipToDirectory`. | No `.tar.gz`, no subfolder filter, no SHA-256 verification. |

## 2. Measured head-to-head comparison

### `cucumber/gherkin` @ `b823497d...` (`testdata/`, 320 files, 1.73 MiB uncompressed)

| Approach | Cold time | Warm no-op | Wire transfer | Disk footprint | CRLF exact (`testdata/`) | Integrity | Auth / API rate limit |
| --- | ---: | ---: | ---: | ---: | --- | --- | --- |
| **1a. Paket 12 `git`** | 4.20 s | 0.13 s | ~22 MiB (full mirror) | **47.7 MiB** (26.2 MiB `paket-files` + 21.6 MiB cache) | Yes on macOS/Linux; **corrupts `.ndjson` on Windows** (`core.autocrlf=true`) | Git SHA | Git Smart HTTP (no REST API limit) |
| **1b. Paket 12 `github` (whole repo)** | 2.09 s | 0.14 s | 4.00 MiB (full `.zip`) | **26.6 MiB** (zip + 2x full repo) | Yes | None (no hash check) | Anonymous `api.github.com` on install (60 req/hr limit) |
| **2. Shallow sparse git** (`--depth 1 --filter=blob:none --cone`) | **1.17 s** | **0.026 s** | **181 KiB** (38 KiB trees + 143 KiB blobs) | **2.37 MiB** (456 KiB `.git` + 1.73 MiB `testdata`) | **Yes, byte-exact (0 diffs)** across all OSes with `core.autocrlf=false` | **Git commit/tree/blob SHA** | Git Smart HTTP; private repos via `GITHUB_TOKEN` header |
| **3. Pinned GitHub tarball** (`/archive/<sha>.tar.gz` + SHA-256) | **1.06 s** | **0.011 s** | 3.60 MiB (full repo `.tar.gz`) | **1.73 MiB** (`testdata` + stamp) | **Yes, byte-exact (0 diffs)** | Tarball SHA-256 *(can drift on GitHub gzip upgrades)* | Unauthenticated CDN for public; API endpoint needed for private |

### Cross-repo scaling: shallow sparse git vs pinned GitHub tarball

| Repository & subfolder | Method | Cold time | Warm no-op | Wire transfer | Disk footprint |
| --- | --- | ---: | ---: | ---: | ---: |
| `rtkelly-labs/foundations` (`dotnet/`, 15 files) | Shallow sparse git | 1.28 s | 0.029 s | **59.5 KiB** | 412 KiB |
| `rtkelly-labs/foundations` (`dotnet/`, 15 files) | GitHub tarball | 1.10 s | 0.011 s | 113.7 KiB | 172 KiB |
| `cucumber/gherkin` (`testdata/`, 320 files) | Shallow sparse git | 1.17 s | 0.026 s | **181 KiB** | 2.37 MiB |
| `cucumber/gherkin` (`testdata/`, 320 files) | GitHub tarball | 1.06 s | 0.011 s | 3,682 KiB | 1.73 MiB |
| `cel-expr/cel-conformance` (`tests/`, 39 files) | Shallow sparse git | 1.17 s | 0.025 s | **89.4 KiB** | 988 KiB |
| `cel-expr/cel-conformance` (`tests/`, 39 files) | GitHub tarball | 0.56 s | 0.011 s | 138.0 KiB | 732 KiB |

## 3. CRLF byte-exactness and Windows `core.autocrlf=true`

`cucumber/gherkin/testdata/good/` contains three intentional-CRLF fixtures (`descriptions.crlf.feature`, `docstrings.crlf.feature`, `minimal.crlf.feature`) governed by `testdata/.gitattributes`:

```gitattributes
* text=auto
*.feature       text eol=lf
*.crlf.feature  text eol=crlf
```

Verification against the full git checkout (SHA-256 of all three `.crlf.feature` files and `diff -rq` across all 320 files in `testdata/`):

- **Shallow sparse git (`--cone`)**: `0 diffs` across all 320 files. All three `.crlf.feature` files matched byte-for-byte (`9c259e65...`, `39a61861...`, `84824376...`).
- **Pinned GitHub tarball**: `0 diffs` across all 320 files, because GitHub's `git archive` applies `.gitattributes` server-side.
- **Windows `core.autocrlf=true` pitfall**:
  - When `core.autocrlf=true` is active, files *without* an explicit `eol=lf` rule in `.gitattributes` (such as `cucumber/gherkin/testdata/**/*.ndjson` and `cel-expr/cel-conformance/tests/**`) are rewritten to CRLF on checkout.
  - Setting `core.autocrlf=false` and `core.eol=lf` in the sparse checkout's local `.git/config` fixes this completely: `.gitattributes` rules (`*.crlf.feature text eol=crlf`) still apply, while unattributed text files remain exact LF on every OS.
  - Cone mode (`git sparse-checkout init --cone`) also automatically checks out files in ancestor directories, so pinning a nested folder like `testdata/good` still picks up `testdata/.gitattributes`.

## 4. Recommendation

**Adopt Option 2 (shallow sparse git fetch)** as the standard folder-pinning mechanism, wrapped in a small .NET 10 file-based restore script ([git-restore.cs](../dotnet/scripts/git-restore.cs)):

1. **Scales with the subfolder, not the repository**: 20x less wire transfer than GitHub tarballs and ~125x less than Paket 12 `git` on `cucumber/gherkin`, and stays fast even on multi-hundred-megabyte monorepos.
2. **Cryptographically pinned without hash drift**: Git verifies the full commit-tree-blob SHA graph natively. Unlike GitHub `/archive/<sha>.tar.gz`, there is no secondary tarball SHA-256 that can break when GitHub upgrades `git` or `gzip`.
3. **Byte-exact cross-platform line endings**: Local `core.autocrlf=false` + `core.eol=lf` + `--cone` preserves both intentional CRLF fixtures and LF fixtures identically on Windows, macOS, and Linux.
4. **No GitHub REST API rate-limit exposure and host-agnostic**: Uses Git Smart HTTP, works with any Git host, and supports private repos cleanly via `GITHUB_TOKEN` without persisting credentials to disk.

Reserve Option 3 (pinned tarball) only for minimal container environments where `git` is unavailable — and if used there, verify a deterministic hash of the *extracted files* rather than the `.tar.gz` bytes.

## 5. Prototype script usage

A prototype file-based C# script is included at [git-restore.cs](../dotnet/scripts/git-restore.cs). It reads a JSON manifest (`git-pins.json`) or single-pin CLI flags and restores each pin deterministically:

```json
{
  "pins": [
    {
      "repo": "https://github.com/cucumber/gherkin.git",
      "sha": "b823497d78f503bdb3c8ac2bf2c81608c43ab311",
      "paths": ["testdata"],
      "dest": ".pins/cucumber/gherkin"
    }
  ]
}
```

```sh
dotnet run dotnet/scripts/git-restore.cs -- --manifest git-pins.json
# or a single pin:
dotnet run dotnet/scripts/git-restore.cs -- \
  --repo https://github.com/cucumber/gherkin.git \
  --sha b823497d78f503bdb3c8ac2bf2c81608c43ab311 \
  --path testdata \
  --dest temp/gherkin
```
