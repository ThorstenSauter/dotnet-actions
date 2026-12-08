# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this repo is

A collection of reusable **composite GitHub Actions** for .NET projects, consumed from other repos as
`ThorstenSauter/dotnet-actions/<action-dir>@<tag>`. Each action lives in its own top-level directory with an
`action.yml` and a `README.md`. The actions are `build-and-test/` and `pack-and-publish/`.

The .NET code in `tests/` (plus the root `global.json`) is **not** a product — it's a tiny sample solution that CI runs
the action against. The root `global.json` has to stay at the repo root because `dotnet test` reads the
`test.runner` setting from the working directory, and the action runs from the workspace root.

## Commands

```bash
# Build and test the self-test solution the same way the action does
dotnet build tests/SelfTest.slnx -c Release -p:ArtifactsPath="$PWD/artifacts"
dotnet test --solution tests/SelfTest.slnx -c Release --no-build -p:ArtifactsPath="$PWD/artifacts" \
  --coverage --coverage-output-format cobertura --results-directory ./coverage
# SelfTest.E2E fails unless Playwright's chromium is installed:
pwsh artifacts/bin/SelfTest.E2E/release/playwright.ps1 install chromium

# Lint (same as CI)
docker run --rm -v "$PWD:/repo" -w /repo rhysd/actionlint:1.7.12
docker run --rm -v "$PWD:/repo" -w /repo ghcr.io/zizmorcore/zizmor:latest --offline .
```

On Windows Git Bash, prefix the docker commands with `MSYS_NO_PATHCONV=1` and use `$(pwd -W)` instead of `$PWD`.
actionlint only checks workflows; zizmor also audits `build-and-test/action.yml`.

## `build-and-test` action flow

`build-and-test/action.yml` runs these steps in order:

1. **Validate inputs** (`id: inputs`) normalizes the boolean inputs (`true`/`false`, case-insensitive, anything else
   fails) into step outputs. Later steps must gate on `steps.inputs.outputs.<name>`, never on raw `inputs.<name>`.
2. `actions/setup-dotnet` with the SDK version from `global-json-file`. The NuGet feed is optional (an empty
   `source-url` is skipped).
   - **Trust the ASP.NET Core development certificate** (on by default, `trust-dev-certificate`), one step per
     `runner.os`, because `dotnet dev-certs https --trust` only runs unattended on Linux. Linux: `--trust` with
     `SSL_CERT_DIR` already exported (dev-certs exits with 4, partial trust, otherwise), then written to `GITHUB_ENV`
     as the trust directory plus the existing `SSL_CERT_DIR` or OpenSSL's `OPENSSLDIR/certs` (never the trust
     directory alone, which would drop the system CAs). Windows: the PEM export (public certificate only) into
     `Cert:\LocalMachine\Root`, since the user's root store shows a confirmation dialog. macOS: `sudo -n security
     add-trusted-cert` into the System keychain. A failed trust warns instead of failing. CI checks it with
     `DevCertificateTests` (.NET's chain build, on all three OSes) and `openssl verify` on Linux; on Linux .NET trusts
     it through its own root store even without `SSL_CERT_DIR`, so only `openssl verify` covers that part.
   - **Select test projects** (`id: test-selection`, only when `test-projects` or `exclude-test-projects` is set and
     tests run): resolves `solution-path` to one `.sln`/`.slnx`, lists its projects with `dotnet sln list`, fails on a
     name that matches no project or a selection that leaves none, and writes `.build-and-test.slnf` next to the
     solution. It runs before the build so a typo fails fast. Project paths in the filter use `/` and the solution is
     referenced by file name, which works on Windows too (`dotnet test --solution` accepts `.slnf` in MTP mode).
3. `dotnet restore` → `dotnet build --no-restore`, both with `-p:ArtifactsPath=<workspace>/artifacts`.
4. Playwright: for each project, runs
   `artifacts/bin/<project>/<configuration lowercased>/playwright.ps1 install [browsers] --with-deps`. Keep the `@(...)`
   wrapper on `$browsers` so a single browser isn't splatted as individual characters, and keep the `$LASTEXITCODE`
   check, because pwsh would otherwise only report the last project's exit code.
5. `actions/github-script` reads `ACTIONS_RUNTIME_TOKEN` / `ACTIONS_RESULTS_URL` (used by TUnit's HTML report upload)
   and passes them as masked step outputs to the Test step's `env` only. Don't `exportVariable` them, which would
   leak them to the caller's later steps.
6. `dotnet test --no-build --solution ... --coverage --coverage-output-format cobertura --results-directory ./coverage`
   (Microsoft.Testing.Platform-style `dotnet test`, not VSTest). `--solution` is the generated solution filter when
   test projects were selected. `--coverage-settings` is the `coverage-settings` input or, when empty, the bundled
   `build-and-test/coverage.settings.xml`, which keeps the extension's default attribute exclusions and drops `*.g.cs`
   sources. Source generators don't reliably mark their output with `[GeneratedCode]`, so the file filter is what
   leaves them out; keep both when editing it.
7. **Report coverage of changed lines** (`id: changed-lines`, only when `changed-lines-base` is set):
   `build-and-test/changed-lines-coverage.ps1` diffs the working tree against the base (`git diff --unified=0`),
   intersects the added/changed lines with the Cobertura `lines/line` entries (merged across reports: covered if any
   report has hits), writes `coveragereport/ChangedLinesGithub.md`, appends it to the job summary and sets the
   `changed-lines-coverage` output. It fails only below `changed-lines-minimum`. Percentages use the invariant culture.
8. ReportGenerator → `$GITHUB_STEP_SUMMARY`, gated on `!cancelled()` and on coverage files existing, so a coverage
   summary still appears when tests fail.

**Script injection:** never interpolate `${{ inputs.* }}` into `run:` scripts. Pass inputs through `env:` and quote
them (`"$VAR"` / `"$env:VAR"`). The quotes in `"$env:VAR"` matter on Windows, where an empty env var is `$null`.

**No caching, on purpose.** Playwright browser caching (via `actions/cache`) and NuGet caching (setup-dotnet `cache`)
were tried and measured in CI in PR #48. Restoring about 300 MB of browsers or 480 MB of packages took about as long as
downloading them. Playwright saved about 7s on Ubuntu and nothing on Windows, where installing Media Foundation through
`--with-deps` takes about 4 minutes. NuGet caching was slower on Windows. The caches also used about 1.5 GB of the
repo's cache quota. Don't reintroduce caching without new measurements.

When changing inputs or behavior, keep `action.yml`'s `description`, the inputs table in `build-and-test/README.md`,
and the usage examples in both READMEs in sync.

## `pack-and-publish` action flow

`pack-and-publish/action.yml` validates `publish` (same boolean normalization) and `version` (SemVer 2.0, leading
`v` stripped so a release tag can be passed directly; exposed as the `version` output), installs the SDK, runs
`dotnet pack -p:Version=... -p:ContinuousIntegrationBuild=true -o artifacts/packages`, fails if no `.nupkg` was
produced, and uploads `artifacts/packages` as a workflow artifact. When publishing, `actions/attest` first creates a
build provenance attestation (skipped with `attest: 'false'`, caller needs `attestations: write`) from a
`sha256sum`-style checksums file listing every `.nupkg`/`.snupkg` **and every `.dll` and `_manifest/**/*.spdx.json`
extracted from the packages**. The SBOM is attested as a provenance subject, not as an SBOM attestation, because
`actions/attest`'s SBOM mode only accepts SPDX 2.x (`spdxVersion` + `SPDXID`) or CycloneDX, and Sbom emits SPDX 3.0.1.
The assemblies are the point: nuget.org adds `.signature.p7s` to each package, so a downloaded `.nupkg` never matches
the attested digest, but its assemblies do. Keep `shasum -a 256` (portable to macOS and Git Bash) and full extraction
plus `find` (unzip's `*` matching across `/` differs between builds). Attestation runs before the push so a failed
attestation never leaves an unattested package on the feed. Then `NuGet/login` exchanges the job's
OIDC token for a short-lived nuget.org key (trusted publishing; the caller needs `id-token: write`), and
`dotnet nuget push --skip-duplicate` pushes the packages; `.snupkg` files beside them go along automatically. There
is no stored API key input on purpose.

## CI and releases

- `.github/workflows/ci.yml`: actionlint + zizmor, then runs `./build-and-test` against `tests/SelfTest.slnx` on
  Ubuntu (x64 and arm64), Windows and macOS (including a Playwright chromium E2E test), a test project selection run
  (`test-projects` and `exclude-test-projects` on Ubuntu arm64 and Windows, without browsers, so running
  `SelfTest.E2E` by mistake fails), a changed-lines run (Ubuntu arm64 and Windows) that rewrites `Calculator.cs`
  uncommitted and checks the report against `HEAD` (one covered, one uncovered line), plus a build-only run with
  `run-tests: 'False'` and a pack-only run of `./pack-and-publish` (`publish: 'False'`, version `v1.2.3-ci.4`) that
  checks the normalized version and the produced `.nupkg`. Publishing itself is only exercised by consuming repos.
  `.github/zizmor.yml` suppresses `self-repository` for `ci.yml` because actionlint doesn't support `$/` yet.
- Releases are published manually as GitHub releases with `vX.Y.Z` tags. `.github/workflows/release.yml` then
  moves the floating major tag (`v4`, …) to the release, unless it's a prerelease or not the highest release in that
  major version. Breaking input changes bump the major version. The "Versions" tag ruleset protects `vX.Y.Z` tags
  (admin-only creation, no updates or deletions, signatures required); the "Major version tags" ruleset covers `v1` and
  `v4` and only blocks deletion, so the workflow can move them. A new major version needs adding to both rulesets before
  its first release, or the workflow can't create the tag.

## Conventions

- **Reference third-party actions by full version tag** (`@vX.Y.Z`), in workflows and in the action files alike.
  `.github/workflows/actions.lock` locks the commits, and CI runs this repo's actions as `$/build-and-test` so the
  lockfile covers the actions they use. Renovate (`.github/renovate.json`, extending
  `local>ThorstenSauter/renovate-config`) updates the tags and regenerates the lockfile. After changing a `uses:` line by
  hand, run `gh actions-lock --migrate-local-actions` and commit the lockfile.
- New inputs should be optional with a backward-compatible default.
- Commit messages use Conventional Commits (`feat:`, `fix:`, `chore(deps):`).
- The READMEs are UTF-8 with BOM (the Write tool drops it, so re-add it). `action.yml` files must not have a BOM:
  zizmor can't parse them with one and silently skips them. YAML/JSON/Markdown use
  2-space indentation (see `.editorconfig`).
