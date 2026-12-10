# DevTools

A developer toolbox that runs on your machine: one app with a command palette, keyboard shortcuts for everything,
and a GoLand-style code editor. It runs as a desktop app (Windows, macOS), a local web app, or a Docker container.
Your data stays in one local SQLite file; there is no account and no server.

v0.1.0 is the foundation: the app shell, Settings, storage, the code editor, and self-updates. The tools arrive
from v1.0.0 (Daily Tracker first). See [docs/ROADMAP.md](docs/ROADMAP.md).

## Install

Download from the repository's [GitHub Releases](https://github.com/brxyxn/devtools/releases).

**Windows (x64):** run `xyxdotdev.DevTools-win-Setup.exe`. No admin rights are needed.
- It installs to `%LOCALAPPDATA%\xyxdotdev.DevTools` and adds Desktop and Start menu shortcuts.
- The installer is not code-signed yet, so SmartScreen may warn about it: choose **More info → Run anyway**.
- To uninstall, use Settings → Apps.

**macOS (Apple silicon):** download `xyxdotdev.DevTools-osx-Portable.zip`, unzip it and move **DevTools** to
Applications.
- The app is signed ad-hoc but not notarized, so the first launch is blocked with "Apple could not verify
  'DevTools'…". Choose **Done** (not Move to Trash), then open **System Settings → Privacy & Security**, choose
  **Open Anyway** and confirm with your password.
- Versions up to 1.0.1 were not signed, and macOS calls them "damaged". To open one anyway, run
  `xattr -dr com.apple.quarantine /Applications/DevTools.app` in Terminal.

**Updates:** the desktop app checks GitHub Releases at launch and downloads a new version in the background. A
banner then offers **Restart to update**; if you choose Later, the update installs at the next start.

**Docker:**

```sh
docker run -d --name devtools -p 127.0.0.1:5024:8080 -v devtools-data:/data ghcr.io/brxyxn/devtools:latest
```

Open http://localhost:5024.
- The database lives in the `devtools-data` volume.
- To update, pull the new image and recreate the container; the app shows a banner when a newer release is out.
- Keep the `127.0.0.1:` prefix: the web app has no login, so it must not be reachable from other machines.

**Where data lives:**
- Windows: `%LOCALAPPDATA%\DevTools`
- macOS: `~/Library/Application Support/DevTools`
- Linux: `~/.local/share/DevTools`
- Docker: `/data`

Set `DEVTOOLS_DATA_DIR` to use another folder. A backup is taken before every database upgrade.

## Run from source

You need:
- the .NET 10 SDK (the version is pinned in [global.json](global.json))
- Node.js 22.12 or later. `dotnet build` runs Vite to bundle the Monaco editor; there is no separate npm step.

```sh
dotnet run --project src/DevTools.Web       # web app → http://localhost:5024
dotnet run --project src/DevTools.Desktop   # desktop window
```

A build from source runs in Development mode:
- Home shows a code editor demo.
- No update check runs at launch.
- Updates only work in an installed copy.

To keep test data away from your real database, set `DEVTOOLS_DATA_DIR` to another folder first.

## Test

```sh
dotnet test                            # xUnit + bUnit, all projects
dotnet format --verify-no-changes      # the same format check CI runs
```

## Release

1. Add the version's section to [CHANGELOG.md](CHANGELOG.md).
2. Merge to `main`.
3. Push a tag: `git tag v0.1.1 && git push origin v0.1.1`.

Only push the tag. Don't create the release on GitHub yourself: a release made there is published straight away,
before any installer is in it, and the workflow stops when it finds one. A pre-release tag (`v0.1.1-rc.1`) is a safe
trial run: it is published as a pre-release, which installed apps and Docker's `:latest` ignore.

[release.yml](.github/workflows/release.yml) then:
1. Runs the tests.
2. Creates a draft GitHub Release with that changelog section.
3. Builds the Windows and macOS installers and update packages with Velopack.
4. Pushes the Docker image to GHCR.
5. Publishes the release, which is when installed apps see the update.

To try an update locally without GitHub, pack two versions with `vpk pack` into one folder, then start the
installed app with `DEVTOOLS_UPDATE_FEED` set to that folder.

## Project layout

```
src/DevTools.Core      pure logic: tool registry, shortcuts, update flow (no I/O)
src/DevTools.Data      SQLite (EF Core), settings, secrets, backups
src/DevTools.UI        Blazor components: shell, Settings, code editor (Monaco via Vite)
src/DevTools.Web       the ASP.NET Core host; runs alone or inside the desktop app
src/DevTools.Desktop   Photino window + Velopack updater
tests/                 one test project per source project
docs/                  roadmap, architecture, specs
```

Read [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the decisions behind the code.

## Contributing

Issues and pull requests are welcome: see [CONTRIBUTING.md](CONTRIBUTING.md). Report security problems privately, as
described in [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE)
