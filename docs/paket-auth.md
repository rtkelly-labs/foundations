# Paket authentication for foundations files

The recommended `git` dependency clones this public repository directly over HTTPS and needs no GitHub token:

```
group Build
  git https://github.com/rtkelly-labs/foundations.git <sha>
```

The rest of this page applies only to repositories still using legacy file-by-file `github` entries.

## Legacy `github` entries

Paket resolves each `github` dependency through `api.github.com`. Anonymous calls share a limit of 60 an hour per IP address, and hosted runners share IP addresses, so anonymous restores in CI fail at random with `403 API rate limit exceeded`.

Paket sends a token for a `github` line only when that line names an auth key after the path:

```
group Build
  github rtkelly-labs/foundations:<sha> dotnet/Common.props github
```

Paket looks the key up in its credential store. In CI, fill the store with the job's own token before any Paket command:

```sh
dotnet tool restore
dotnet paket config add-token github "${PAKET_GITHUB_TOKEN}"   # env: PAKET_GITHUB_TOKEN: ${{ github.token }}
dotnet paket restore
```

The reusable `dotnet-ci.yml` and `dotnet-cli-native.yml` workflows still run this step so legacy consumers continue to work during migration.

- Without a stored token, Paket fetches anonymously, which is fine on a developer machine.
- `paket.lock` records the key, so run `dotnet paket install` after adding it.
- Paket reads the `PAKET_GITHUB_API_TOKEN` environment variable only for external lock files. It doesn't authenticate `github` dependencies.
