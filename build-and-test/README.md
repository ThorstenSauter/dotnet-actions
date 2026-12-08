# Build solution and run tests

## Behavior

This action installs the .NET SDK with the version specified in the given `global.json` file and optionally connects it
to a custom NuGet feed. It then builds the given solution with the given run configuration. As an optional step, which
is enabled by default, it runs all tests, collects Cobertura code coverage and publishes a coverage summary to the job
summary. The coverage summary is also published when tests fail. Playwright browsers can optionally be installed for
the test projects that need them.

Generated code is left out of the coverage by default: the action passes its own
[`coverage.settings.xml`](./coverage.settings.xml) to the coverage extension, which excludes source generator output
(`*.g.cs` files, e.g. `[LoggerMessage]` and `[GeneratedRegex]` code) and code marked with `[GeneratedCode]`,
`[CompilerGenerated]`, `[ExcludeFromCodeCoverage]`, `[DebuggerHidden]` or `[DebuggerNonUserCode]`. Pass your
own [settings file](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-extensions-code-coverage)
with `coverage-settings` to change that.

With `changed-lines-base`, the action also reports how many of the lines changed since that git revision are covered,
per file with the uncovered line numbers, at the top of the job summary. Only lines that appear in the coverage
report count, so comments, blank lines, generated code and non-.NET files are ignored. The report only fails the action
when `changed-lines-minimum` is set and the coverage is below it.

The tests can be limited to some of the solution's projects with `test-projects`, or some projects can be skipped with
`exclude-test-projects`, e.g. to run fast unit tests on every pull request and slow end-to-end tests in a separate job.
The whole solution is still built. The action writes the selected projects to a solution filter,
`.build-and-test.slnf`, next to the solution file and runs `dotnet test` on it. A name that matches no project in the
solution fails the action before the build.

By default the action also creates the ASP.NET Core HTTPS development certificate and trusts it for the rest of the
job, so tests can call services that serve HTTPS with it, e.g. .NET Aspire resources such as the Azure Cosmos DB
emulator. Hosted runners have no trusted development certificate, and `dotnet dev-certs https --trust` doesn't run
unattended on Windows and macOS, so the action trusts it per operating system:

- **Linux:** `dotnet dev-certs https --trust`, which adds it to .NET's own root store and to
  `~/.aspnet/dev-certs/trust` for OpenSSL-based clients (curl, git, ...). OpenSSL only reads that directory through
  `SSL_CERT_DIR`, so the action sets `SSL_CERT_DIR` for the job's later steps, to that directory plus the one already
  in `SSL_CERT_DIR` or else OpenSSL's default.
- **Windows:** the machine's root store, which needs administrator rights.
- **macOS:** the System keychain, through passwordless `sudo`.

Hosted runners meet all three. Where trusting fails, e.g. on a self-hosted runner without those rights, the action
warns and goes on. Set `trust-dev-certificate: 'false'` to skip it; on self-hosted runners the trusted certificate
stays on the machine after the job.

## Requirements

- Tests are run with `dotnet test --solution ... --coverage`, which requires the
  [Microsoft.Testing.Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro) mode of
  `dotnet test`. Enable it in your `global.json`:

  ```json
  {
    "test": {
      "runner": "Microsoft.Testing.Platform"
    }
  }
  ```

- Test projects need the `Microsoft.Testing.Extensions.CodeCoverage` package for coverage collection.

## Inputs

All boolean inputs accept `true` or `false` (case-insensitive); any other value fails the action.

| Name                    | Required | Default       | Description                                                                                                                 |
|-------------------------|----------|---------------|-----------------------------------------------------------------------------------------------------------------------------|
| `nuget-feed-uri`        | no       | `''`          | The URI of a custom NuGet feed to connect to. Leave empty to only use the default feeds.                                    |
| `nuget-auth-token`      | no       | `''`          | The token used to authenticate to the custom NuGet feed specified in `nuget-feed-uri`.                                      |
| `configuration`         | no       | `Release`     | The configuration to build the solution in.                                                                                 |
| `global-json-file`      | no       | `global.json` | The path to the `global.json` file specifying the .NET SDK version to install.                                              |
| `solution-path`         | no       | `.`           | The path to the .NET solution file.                                                                                         |
| `run-tests`             | no       | `true`        | Whether to run tests and publish coverage.                                                                                  |
| `install-playwright`    | no       | `false`       | Whether to install Playwright browsers. Only applies when `run-tests` is `true`.                                            |
| `playwright-projects`   | no       | `''`          | Comma-separated list of test project names (not paths) that use Playwright, e.g. `MyApp.Tests.E2E,MyApp.Integration.Tests`. |
| `playwright-browsers`   | no       | `''`          | Comma-separated list of Playwright browsers to install, e.g. `chromium` or `chromium,firefox`. Empty installs all browsers.  |
| `test-projects`         | no       | `''`          | Comma-separated list of project names (not paths) whose tests are run, e.g. `MyApp.Tests.Unit`. Empty runs every project.   |
| `exclude-test-projects` | no       | `''`          | Comma-separated list of project names (not paths) whose tests are skipped, e.g. `MyApp.Tests.E2E`.                          |
| `coverage-settings`     | no       | `''`          | The path to a code coverage XML settings file. Empty uses the action's own settings, which leave out generated code.        |
| `changed-lines-base`    | no       | `''`          | A git revision to report the coverage of changed lines against, e.g. `HEAD^1` on a pull request's merge commit.             |
| `changed-lines-minimum` | no       | `''`          | The coverage of changed lines in percent (0-100) below which the action fails. Empty never fails.                           |
| `trust-dev-certificate` | no       | `true`        | Whether to create and trust the ASP.NET Core HTTPS development certificate for the rest of the job.                         |

## Outputs

| Name                     | Description                                                                                                                     |
|--------------------------|---------------------------------------------------------------------------------------------------------------------------------|
| `changed-lines-coverage` | The percentage of coverable changed lines that are covered, e.g. `87.5`. Empty without `changed-lines-base` or coverable lines. |

## Example

```yaml
name: Build solution and run tests

on:
  pull_request:
    branches:
      - main

concurrency:
  group: ${{ github.workflow }}-${{ github.ref }}
  cancel-in-progress: true

jobs:
  build:
    name: Build solution and run tests
    runs-on: ubuntu-latest
    permissions:
      contents: read
    timeout-minutes: 15
    steps:
      - name: Checkout repository
        uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
        with:
          persist-credentials: false
      - name: Build solution and run tests
        uses: ThorstenSauter/dotnet-actions/build-and-test@v4
        env:
          Test__Input: 'Test' # Injecting configuration for tests
        with:
          # Only needed for packages from a custom feed, e.g. GitHub Packages
          nuget-auth-token: ${{ secrets.NUGET_GITHUB_PACKAGES_TOKEN }}
          nuget-feed-uri: ${{ vars.NUGET_FEED_URI }}
```

### With Playwright

```yaml
      - name: Build solution and run tests
        uses: ThorstenSauter/dotnet-actions/build-and-test@v4
        with:
          install-playwright: 'true'
          playwright-projects: 'MyApp.Tests.E2E'
          playwright-browsers: 'chromium'
```

### Coverage of a pull request's changed lines

On `pull_request`, `actions/checkout` checks out the merge commit, whose first parent is the base branch, so
diffing against `HEAD^1` gives exactly the pull request's changes. Fetch one more commit for it:

```yaml
      - name: Checkout repository
        uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
        with:
          fetch-depth: 2
          persist-credentials: false
      - name: Build solution and run tests
        uses: ThorstenSauter/dotnet-actions/build-and-test@v4
        with:
          changed-lines-base: 'HEAD^1'
          changed-lines-minimum: '80' # Optional; without it the report never fails the job
```

### Unit tests and end-to-end tests in separate jobs

```yaml
  unit-tests:
    # ...
    steps:
      - name: Build solution and run unit tests
        uses: ThorstenSauter/dotnet-actions/build-and-test@v4
        with:
          exclude-test-projects: 'MyApp.Tests.E2E'

  e2e-tests:
    # ...
    steps:
      - name: Build solution and run end-to-end tests
        uses: ThorstenSauter/dotnet-actions/build-and-test@v4
        with:
          test-projects: 'MyApp.Tests.E2E'
          install-playwright: 'true'
          playwright-projects: 'MyApp.Tests.E2E'
          playwright-browsers: 'chromium'
```
