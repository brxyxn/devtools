# Contributing

Thanks for your interest in DevTools. Bug reports, ideas and pull requests are welcome.

## Before you start

- **Bugs:** open an issue with the version (Settings → Updates), the channel (desktop, web or Docker), your OS and
  the steps to reproduce it.
- **New tools or larger changes:** open an issue first to agree on the scope and the design. Each tool has a
  written spec in [docs/specs](docs/specs) before any code, and screens are designed before they are built.
- **Security problems:** don't open an issue; see [SECURITY.md](SECURITY.md).

Everyone taking part follows the [code of conduct](CODE_OF_CONDUCT.md).

## Build and test

You need the .NET 10 SDK (pinned in [global.json](global.json)) and Node.js 22.12 or later.

```sh
dotnet build                                   # also bundles Monaco with Vite
dotnet test                                    # all test projects
dotnet format --verify-no-changes              # the format check CI runs
dotnet run --project src/DevTools.Web          # http://localhost:5024
```

Set `DEVTOOLS_DATA_DIR` to a throwaway folder so you don't touch your real database. The browser tests in
`tests/DevTools.E2E` need Chromium once: after a build, run
`pwsh tests/DevTools.E2E/bin/Debug/net10.0/playwright.ps1 install chromium`.

## How the code is organised

Read [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) first. The main rules:

- A tool is a self-contained module: `src/DevTools.UI/Tools/<Name>/` for the UI, `src/DevTools.Core/<Name>/` for
  the logic (no I/O), and tests next to them. Adding a tool should not need changes to the shell.
- Logic goes in `DevTools.Core` with xUnit tests; components get bUnit tests; a user flow gets a Playwright test.
- Keep it local: no account, no telemetry, nothing leaves the machine unless the user sets up an AI provider.

## Pull requests

- One change per pull request, with tests. CI must pass: format check, build with warnings as errors, tests.
- Add a line under `## [Unreleased]` in [CHANGELOG.md](CHANGELOG.md), written for the person installing the update.
- Use [Conventional Commits](https://www.conventionalcommits.org/) for commit messages (`feat:`, `fix:`, `docs:`…).

By contributing, you agree that your contribution is licensed under the [MIT License](LICENSE).
