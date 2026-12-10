# Architecture

Decisions made during planning (2026-12-02). Change them only with a note here saying why.

## One app, two launchers

A single ASP.NET Core host (Blazor Interactive Server + minimal-API REST) is the whole product.
s
- **Web:** run the host directly or in Docker, open it at localhost.
- **Desktop (Windows + macOS):** a thin native-webview window that starts the same host in-process on a loopback port.

MAUI Blazor Hybrid was rejected: it is a second hosting model (no Kestrel, so REST and Interactive Server would not carry over), the updater does not document support for it, and Mac Catalyst outside the App Store requires paid notarization.

No remote backend. All data is in one local SQLite file.

## Solution layout (target `net10.0`, the LTS)

```
src/
  DevTools.Core      pure logic per tool (no UI, no I/O)
  DevTools.Data      EF Core + SQLite, migrations, repositories
  DevTools.AI        IChatClient factory, tracker functions, transcription
  DevTools.UI        Razor Class Library: shell, design system, one folder per tool
  DevTools.Web       ASP.NET Core host: Program.cs, REST endpoints, hosted services
  DevTools.Desktop   webview window + in-process host + updater
tests/
  DevTools.Core.Tests, DevTools.Data.Tests, DevTools.AI.Tests (xUnit)
  DevTools.UI.Tests (bUnit), DevTools.E2E (Playwright)
docs/                ROADMAP.md, ARCHITECTURE.md, specs/
```

## Tool module contract

Each tool lives in `DevTools.UI/Tools/<Name>/`, implements `IToolModule` (id, title, icon, route, palette actions, shortcuts) and is registered with one DI line. The sidebar, the Ctrl/Cmd+K palette and the shortcut help are generated from the registry. **Adding a tool must not require editing shell code.** Pure logic goes in `DevTools.Core/<Name>/` with unit tests.

Rules every tool follows:

- Every input can be typed, pasted, dropped as a file, or read from the clipboard — never clipboard-only.
- Last input and options persist, so state survives navigation and restart.
- Every advertised shortcut works, and labels show Ctrl or ⌘ according to the platform.
- Destructive actions confirm or offer Undo. No endpoint deletes everything on a missing body.
- Large inputs stay responsive (debounce, virtualize).

## UI

- Hand-rolled components on the CSS tokens in `DevTools.UI/wwwroot/css/tokens.css`. No component library.
- **Design source of truth:** the Penpot design (a Design System page with the colours, type styles, tokens and components, and one page of screens per tool group). It is not stored in this repository. The plain-HTML mockups that Phase 0 used were removed once the screens were in Penpot; keep `tokens.css` and the Penpot tokens in step.
- Dark and light themes with a toggle.
- **Code editor:** Monaco behind our own `CodeEditor.razor` / `DiffEditor.razor` with a thin JS interop module (no third-party Blazor wrapper). A custom GoLand-style keymap lives in one file: duplicate line, move line, delete line, extend/shrink selection, next/previous change, matching brace, fold/unfold, JSON structure outline.
- Mermaid via mermaid.js.

## Persistence

- SQLite file at `%LOCALAPPDATA%\DevTools`, `~/Library/Application Support/DevTools`, or `/data` in Docker; overridable by environment variable. Never inside the install directory (the updater replaces it).
- EF Core migrations applied at startup, after copying the DB file as a backup.
- Store UTC `DateTime` only — SQLite cannot order or compare `DateTimeOffset`, `decimal` or `TimeSpan` in SQL.

## AI

- `Microsoft.Extensions.AI` `IChatClient` abstraction.
- Providers: Anthropic (official `Anthropic` NuGet package, `AsIChatClient`), OpenAI (`OpenAI` + `Microsoft.Extensions.AI.OpenAI`), Azure AI Foundry (the OpenAI client pointed at the Foundry `/openai/v1` endpoint), and **Local model** (v1.0.4: the OpenAI client pointed at any OpenAI-compatible server — Ollama, LM Studio, llama.cpp, vLLM — with an optional key).
- Provider, endpoint, model ID and key are per-provider settings. No model ID is hard-coded.
- `AiProvider` is persisted as its integer (the default provider): new members are appended, never inserted.
- Local models: no key required (`AiProviders.RequiresKey`), endpoint required, 180 s capture timeout (`AiProviders.Timeout`) for cold model loads, models listed through `GET <endpoint>/models` (`ModelCatalog`), `localhost` sent as `127.0.0.1` (Windows tries `::1` first, ~2 s per connect), and a thinking switch (`ai.local.thinking`, default on) that sends `reasoning_effort: none` when off. Traffic stays on the machine unless the user points the endpoint elsewhere. In Docker, `localhost` is the container: use `host.docker.internal`.
- Guardrails: confirmation before destructive AI actions, input size limits, Undo on every applied action.

## Secrets

`ISecretStore` abstraction. v1 stores Data Protection-encrypted values in SQLite; OS keychain can replace it later. On macOS and Docker the Data Protection key ring is not encrypted at rest by default, so treat this as obfuscation until the keychain store exists. Keys never appear in logs or leave the host process except to the chosen provider.

## Loopback safety

Any web page in the user's browser can reach a localhost API. Bind to 127.0.0.1, validate the Host header, and require a per-launch token for the desktop window. Docker mode gets an optional password.

Built in v0.1.0 (2026-12-02), as `LocalRequestGuard` (`DevTools.Web/Security/`), the first middleware:

- **Host header:** ASP.NET Core host filtering with `AllowedHosts: localhost;127.0.0.1;[::1]`. This stops DNS rebinding.
- **Origin check, every channel:** a request whose `Origin` header names another origin gets 403. Browsers always
  send `Origin` on WebSocket handshakes and cross-origin POSTs, and a page cannot forge it. Without this check, any
  site could open the Blazor WebSocket (CORS does not cover WebSockets) and drive the app. Another local port
  (`http://localhost:3000`) counts as another origin. `Origin: null` is refused.
- **Launch token, desktop only:**
  - At each start, `LaunchToken.Create()` makes 256 random bits.
  - The window's first URL is `/_launch/<token>`. That request sets the `devtools_launch` cookie (HttpOnly,
    SameSite=Strict, session) and redirects to `/`.
  - Every other request without that cookie gets 403, compared in constant time.
  - A cookie from an earlier launch no longer matches.

  The token only exists in the desktop process and the window's own history. Because `DevTools.Web` registers no
  `LaunchToken`, the web app and Docker image have no token check.
- **Checked on Windows:** the window loaded normally (launch 302, page, negotiate, circuit). From outside,
  `/`, `/health`, `/_blazor/negotiate` and a guessed launch URL all got 403, and so did a browser tab. On the web
  app, a WebSocket upgrade to `/_blazor` got 101 from its own origin and 403 from `https://evil.example` and
  `http://localhost:3000`.
- **Still open:** a password for Docker or the web app if it is ever exposed beyond loopback (deferred, see the
  kickoff decisions). Anything running locally as the same OS user can still read the token from the process; the
  guard protects against web pages, not local malware.

## Voice

Microphone PCM is captured in the page with an AudioWorklet, resampled to 16 kHz mono, pulled by the host over the Blazor circuit (`IJSStreamReference`, see the v1.0.0 decisions) and transcribed by Whisper.net (`Whisper.net` + `Whisper.net.Runtime`; `base` model downloaded on first use, selectable in Settings). No ffmpeg. Cloud transcription would go behind the same `ITranscriber` interface; it is parked (see `docs/ROADMAP.md`).

## Updates and packaging

- Velopack with GitHub Releases as the feed. Settings → "Check for updates" plus a silent check at launch; download, then "Restart to update".
- Docker users see "new version available" with a link.
- No paid code signing yet: Windows shows a SmartScreen warning; macOS needs "Open Anyway" in System Settings.
- macOS bundles are ad-hoc signed (`vpk pack --signAppIdentity -`, since v1.0.2). Unsigned, Gatekeeper calls a downloaded app "damaged" on Apple silicon and offers no "Open Anyway". vpk always signs with the hardened runtime, so `src/DevTools.Desktop/macos/DevTools.entitlements` allows .NET's JIT, native libraries and the microphone (`device.audio-input`). `release.yml` verifies the signature before uploading. Developer ID signing and notarization ($99/year) would remove the warning and keep macOS permissions stable across updates; an ad-hoc signature changes every build, so macOS may ask for the microphone again after an update.

`release.yml` on `v*` tags: `test` (ubuntu) → `draft` (GitHub Release from the CHANGELOG section) → `desktop` matrix (`windows-latest` win-x64, `macos-latest` osx-arm64: `dotnet publish --self-contained`, `vpk download github`, `vpk pack`, `vpk upload github --merge`) and `docker` (push web image to GHCR) → `publish` (draft → published). `ci.yml` runs format check, build and tests on every PR, and builds the Docker image without pushing it. Details in "Updates and release decisions" below.

## Decisions at v0.1.0 kickoff (2026-12-02)

- **Repository:** `xyxdotdev/toolbox`, private. The product name stays DevTools. *Since v1.15.3 the public repository is `brxyxn/devtools`, under the MIT License (see Open source below).*
- **Updates while private:** GitHub Release assets in a private repo need auth. Settings → Updates gets an optional "GitHub token (private repo)" field, stored with `ISecretStore` and passed to Velopack's GitHub source. Remove it when the repo goes public. *Removed in v1.15.3.*
- **Front-end assets:** `src/DevTools.UI/package.json` pins `monaco-editor`; Vite bundles Monaco (ESM + workers; all languages, see the code editor decisions) with our `codeEditor.js` / `keymap.js` into `wwwroot/dist/`. An MSBuild target runs `npm ci` + `vite build` on every `dotnet build`; `wwwroot/dist/` is gitignored. Node 22 LTS is a build requirement (also in CI). No CDN — the desktop app must work offline.
- **Docker password:** deferred until the web build is deployed somewhere. Docker binds to localhost only for now.
- **Code comments:** explanatory comments are `// DEV NOTE:` notes, often comparing a C# idiom with its Go or TypeScript counterpart.

## Shell decisions (v0.1.0, 2026-12-02)

- **Settings storage:** the shell reads and writes settings through `ISettingsStore` (Core), backed by the SQLite `Setting` table since the data milestone (an in-memory store stood in before it). Browser `localStorage` was rejected: the desktop window gets a new port, and so a new origin, on every launch.
- **Ctrl vs ⌘:** decided on the server from the request (`Sec-CH-UA-Platform`, then `User-Agent`), falling back to the host OS when the user agent is the desktop webview's "Photino WebView" (`PlatformDetector`). Labels are right in the first paint; no JS detection.
- **Keyboard:** one capture-phase `keydown` listener in `wwwroot/js/shell.js`, because only JS can call `preventDefault()` in time. .NET sends it the bindings (built from `GlobalActions`, the Alt+digit jumps and the page's actions) and handles every match, so the palette, shortcut help and bound keys come from the same lists. Combos use one canonical form on both sides (`KeyChord.Canonical`).
- **Theme without flash:** `App.razor` renders `data-theme` from the saved setting; a tiny inline script resolves "System" before first paint; `shell.js` follows OS changes afterwards.
- **Page actions:** pages register through `<ShellPage>` with `PageAction(ToolAction, EventCallback)`. `EventCallback` re-renders the page after a shortcut or palette run, which a plain `Func<Task>` would not.
- **No demo tool in the app:** v0.1.0 ships with Home only; `SampleTool` lives in `DevTools.UI.Tests` and proves a registered tool reaches the sidebar, palette, shortcut help and Home grid.

## Data decisions (v0.1.0, 2026-12-02)

- **Stores are singletons over `IDbContextFactory`:** every call creates and disposes its own `DbContext`, because Blazor Server components and singletons outlive a request and a `DbContext` is not thread-safe.
- **Writes are SQLite upserts** (`INSERT … ON CONFLICT DO UPDATE`) through `ExecuteSqlAsync`, so two tabs saving the same new key cannot race.
- **Startup:** `DatabaseInitializer` is a hosted service, so it runs before Kestrel accepts requests. If the database file exists and migrations are pending, it backs up first; a failed backup stops startup.
- **Backups:** SQLite's online backup API (consistent while the app is running, unlike a file copy) to `devtools.db.bak-<version>-<yyyyMMddTHHmmssZ>` next to the database. The timestamp keeps several backups of the same version, which happens in development and with "Back up now". The newest five are kept (user decision); manual and startup backups share that limit.
- **WAL mode:** EF Core creates the database in write-ahead-log mode, so `devtools.db-wal` and `devtools.db-shm` sit next to it. Settings → Data counts the WAL in the size.
- **Tool state limit:** `IToolStateStore.SetAsync` returns `false` for values over 10 MB (user decision) and removes the older value, so a stale input is never "restored".
- **Data Protection keys** live in `<data dir>/keys`, so secrets and antiforgery tokens survive updates. On Windows the keys are DPAPI-protected; elsewhere they are plain files (see Secrets).
- **Open folder** is shown only in the desktop app: it runs on the server, which is the user's machine only there.
- **`dotnet ef`** is a local tool pinned in `dotnet-tools.json` (`dotnet tool restore`). Migrations are generated code (`generated_code = true` in `.editorconfig`).

## Code editor decisions (v0.1.0, 2026-12-02)

- **Components:** `DevTools.UI/Editor/` holds `CodeEditor.razor`, `DiffEditor.razor` and `EditorInterop` (the only C# that talks to `Scripts/codeEditor.js`). Pages bind with `@bind-Value`; `ValueChanged` fires 300 ms after typing stops, on blur, and for an edit still pending when the component is disposed.
- **No echo, no clobbering:** `EditorText` pushes `Value` to the browser only when the *parameter* changed, never because it differs from the editor text. A parent that passes `Value` one way therefore cannot wipe what the user typed. Text from .NET is applied as an edit operation, so it can be undone, and is not reported back.
- **Long texts:** SignalR caps a browser → server message at 32 KB. Texts up to 8,000 characters come back inline; longer ones are announced and read with `IJSStreamReference` (chunked, up to 64 MB). Checked with 869 K characters of non-ASCII text.
- **Keymap:** `Scripts/keymap.js` binds the GoLand keys as global Monaco keybinding rules that call Monaco's own commands, so every action is a normal edit and undo works (checked: move line, then Ctrl+Z). `EditorKeymapSyncTests` fails when `keymap.js` and `EditorKeymap.cs` (shortcut help) list different keys. The platform comes from .NET (`PlatformDetector`), the same one the labels use.
- **Desktop user agent:** Monaco decides Ctrl vs ⌘ from `navigator.userAgent`, and Photino's default ("Photino WebView") names no OS, so on a Mac every editor shortcut, undo included, would want Ctrl. The desktop window sets a user agent that names the OS (`DevTools.Desktop/Program.cs`).
- **Theme:** two Monaco themes are built at runtime from `tokens.css` (read from hidden `data-theme` probe elements), and `codeEditor.js` follows `<html data-theme>` with a `MutationObserver`. No second colour list to keep in sync; the C# side does not need to tell editors about theme changes.
- **Workers:** Monaco 0.58 does not get its core editor worker bundled by Vite on its own ("Failed to load worker script for label: editorWorkerService"), so `codeEditor.js` imports all workers with Vite's `?worker` suffix and returns them from `MonacoEnvironment.getWorker`. Monaco is bundled whole (`editor.main`, every language); see the comment in `codeEditor.js`.
- **Browser-reserved keys:** in a normal browser tab Ctrl+W closes the tab before the page sees it; the desktop window does not have that problem. Ctrl+R (replace) and Ctrl+-/= (fold) are taken by the editor while it has focus.
- **Demo:** Home shows a `CodeEditor` demo only when the host runs as Development, with a language picker and a sample marker.
- **Build fix:** `IncludeFrontendOutput` drops `wwwroot/dist` files that Vite deleted. Without it, any change to Monaco's hashed chunk names failed the static web assets step ("No file exists for the asset").

## Updates and release decisions (v0.1.0, 2026-12-02)

- **One update flow, two sources.** `UpdateService` (Core) owns the state machine and the last check time (`Setting`): check → up to date / available / downloading → ready, or failed / unsupported with a message. `VelopackUpdateService` (Desktop) finds, downloads and applies updates with Velopack's `GithubSource`. `GitHubReleaseUpdateService` (Web, for web and Docker) only asks `GET /repos/brxyxn/devtools/releases/latest` and reports. The desktop launcher registers its updater in the `configure` callback; `TryAdd` keeps the web one out.
- **When it checks.** `UpdateCheckAtLaunch` waits 5 s after start, then checks if "Check automatically at launch" is on (default on). It is skipped in Development. The palette's "Check for updates" opens Settings → Updates and starts a check. Failures never throw: they become the status line ("No release found on GitHub.").
- **Banner.** `UpdateBanner` sits under the top bar. On the desktop, "Restart to update" calls `ApplyUpdatesAndRestart`. "Later" hides the banner until the next launch, and Velopack installs a downloaded update at the next start anyway (`VelopackApp.Run`, auto-apply is on by default). Web and Docker show "is available" with the `docker pull` hint and no restart button. In the desktop window, "What's new" opens the default browser from the server, because a link would replace the app's own page.
- **Pack id `xyxdotdev.DevTools`.** Velopack installs to `%LOCALAPPDATA%\<packId>` and deletes that folder on uninstall. With the id `DevTools` that would be the data folder. The id is fixed for good: changing it breaks updates for installed copies.
- **Release order.** `gh release create --draft` first. Both desktop jobs then `vpk upload github --merge` into that draft (per-OS channels `win` / `osx` keep their feeds apart). The draft is published only after both desktop jobs and the Docker push succeed, so no installed app sees a half-uploaded release. A version with a `-suffix` is published as a pre-release, which neither updater follows.
- **The workflow owns the release (learned from v0.1.0, 2026-12-03).** A release created by hand in the GitHub UI is published at once and empty. The first v0.1.0 run then created a second release, a draft, and uploaded the packages to it. Its publish step looked the release up by tag, and GitHub's lookup by tag never returns drafts, so it found the empty release and the draft with the packages stayed unpublished.
  - Now the `draft` job stops with an error if the tag already has a published release, or more than one release.
  - It reuses its own draft when a job is re-run.
  - It passes the release id to `publish`, which publishes by id. Never create the release by hand; push the tag.
- **Release notes** come from the version's section of `CHANGELOG.md` (a pre-release without its own section uses its base version's) (`.github/scripts/release-notes.sh`, called with `bash` because Git on Windows does not keep the executable bit). The draft job fails when the section is missing.
- **Docker.** Multi-stage build. Node is copied into the SDK stage because `dotnet publish` runs Vite. `global.json` is left out: it pins the 10.0.4xx SDK band, which the SDK image may not have. The image runs as the non-root `$APP_UID`, stores data in the `/data` volume and listens on 8080. Publish it on loopback only (`-p 127.0.0.1:5024:8080`); `AllowedHosts` accepts localhost.
- **Local update test.** `DEVTOOLS_UPDATE_FEED=<folder from vpk pack>` points the desktop updater at a local feed. Checked on Windows (2026-12-02):
  - Setup.exe `--silent` installed 0.1.0 in 3 s, and the Velopack install hook exited in 0.2 s.
  - The launch check found 0.1.1 in the local feed and downloaded it, and the banner appeared.
  - "Restart to update" relaunched as 0.1.1 in about 3 s, which then reported "up to date".
  - Uninstalling removed the install folder and kept the data folder.
  - Caveat: `Update.exe uninstall` does not stop a running app; close it first.
  - This check drove the installed app's UI from a browser tab on its port. Since the launch token, that tab gets
    403; drive the desktop window itself instead.


## Open source (v1.15.3, 2026-12-10)

- **A new repository, not the private one made public.** `brxyxn/devtools` starts from one commit with the code as of v1.15.3, on `main`. `xyxdotdev/toolbox` stays private with the full history (spikes, mockups, earlier specs). `ReleaseFeed` in [UpdateService.cs](../src/DevTools.Core/Updates/UpdateService.cs) points at the new repository and image (`ghcr.io/brxyxn/devtools`); copies installed from the old repository keep checking it, so 1.15.3 is installed by hand once. The Velopack pack id stays `xyxdotdev.DevTools`, so that install lands in the same folder and replaces the old one.
- **License:** MIT ([LICENSE](../LICENSE)), compatible with every dependency (Monaco, Mermaid, jsPDF, Photino.NET, Velopack, Whisper.net, JsonSchema.Net and the Microsoft packages are MIT or Apache-2.0). [CONTRIBUTING.md](../CONTRIBUTING.md) and [SECURITY.md](../SECURITY.md) (private reports through GitHub security advisories) sit at the root.
- **Updates need no token.** The Settings field is gone and `UpdateService.LoadAsync` deletes a token saved by an earlier version (`SecretKeys.LegacyGitHubToken`), so no unused credential stays on the device. The new repository is public from its first commit, so no version needs the token.
- **GitHub-hosted runners only.** On a public repository, a pull request from a fork runs the workflow file from the pull request itself, so it can choose `runs-on: self-hosted` and run anything on that machine. CI and release run on `ubuntu-latest` (plus `windows-latest` / `macos-latest` for the desktop packages), and no self-hosted runner may be registered to the repository. The Perf tests stay skipped in CI: shared machines make wall-clock budgets unreliable.
- **Removed before going public:** the Rider `.idea/` files (now ignored) and the v0.1.0 `spikes/` (their results are below; the code stays in the private repository's history).
## Tracker decisions (v1.0.0, 2026-12-03)

- **Module shape.** Pure logic and models in `DevTools.Core/Tracker/` (`TrackerService`, `TrackerViews`, `TicketKeys`), storage in `DevTools.Data/SqliteTrackerStore.cs` (migration `AddTracker`), the model and Whisper in `DevTools.AI/`, the UI in `DevTools.UI/Tools/Tracker/`, REST in `DevTools.Web/Api/TrackerEndpoints.cs`. The host adds it with one line, `AddTrackerTool(...)` ([TrackerRegistration.cs](../src/DevTools.UI/Tools/Tracker/TrackerRegistration.cs)).
- **Settings sections live with the tool.** AI providers, Voice and Ticket links are components in `Tools/Tracker/Settings/`. The Settings drawer places them; it was already the planned home for those sections (they were placeholders in v0.1.0).
- **Tracker CSS** is loaded by the page through `<HeadContent>`, so the shell stylesheet does not grow with each tool.
- **Item days.** `Item.Day` is the day an item is on now; `Item.OriginDay` is the day it was first planned for and does not change on carry-over, so the age ("carried 2d") survives roll-over. `reschedule` sets both.
- **AI actions.**
  - Every function call that changes data is stored as an `AppliedAction` (state `Applied`, `NeedsConfirmation`, `Declined` or `Rejected`, plus `Detail` and its order) with the item before and after, so Undo and Redo restore exactly.
  - Read-only calls (`list_items`, `plan_day`) are not recorded.
  - `delete_item` never deletes: it stores `NeedsConfirmation` and the user picks Delete or Keep.
  - A provider failure part-way through rolls back the actions already applied, and the capture stores `State`, `Error` and `RetryAfterSeconds` (from a 429) instead.
  - A capture is capped at 20 actions; the rest are `Rejected`.
  - Captures run one at a time through a `Channel<T>` and a `BackgroundService`, so the page never waits on the provider.
- **No key, no AI.** Without a configured provider a capture becomes one plain task (ticket key detected locally), and the Assistant panel points to Settings.
- **Audio over the circuit, not HTTP.** The recording is kept in the page and pulled with `IJSStreamReference` when it ends. There is no audio upload route, so nothing new to guard on loopback.
- **Page shortcuts and text fields.** `KeyChord.SafeInTextFields` lists the chords that may fire while typing; editing keys (`Ctrl+Z`, `Ctrl+V`, modifier-arrows) keep their meaning.
- **Readiness markers for tests.** `shell.js` sets `data-interactive` and `tracker.js` sets `data-tracker-ready` on `<html>` once wired; Playwright waits for them so it never types into the prerendered page.
- **Browser tests.** `DevTools.E2E` runs the real app in-process (`WebApplicationFactory` on Kestrel, scripted model, temp data folder). CI installs Chromium; locally `DEVTOOLS_E2E_CHANNEL=msedge` uses the installed browser.
- **macOS microphone.** `src/DevTools.Desktop/macos/Info.plist` (with `NSMicrophoneUsageDescription`) is filled in by `release.yml` and passed to `vpk pack --plist` on the osx channel.

## JSON Validator decisions (v1.1.0, 2026-12-03)

- **Module shape.** Shared JSON primitives in `DevTools.Core/Json/` (parser, source tree, paths, formatter) so the
  later JSON tools (minifier, diff, path query) reuse them; validator logic in `DevTools.Core/JsonValidator/`; the
  page in `DevTools.UI/Tools/JsonValidator/`. The host adds it with one line, `AddJsonValidatorTool()`.
- **Our own parser, not `Utf8JsonReader`.** `JsonSource` is a strict RFC 8259 recursive-descent parser over the
  UTF-16 string. Reasons:
  - Line and column must match Monaco, which counts UTF-16 code units; `Utf8JsonReader` reports byte offsets
    (and only `BytePositionInLine` plus a line number, with gaps for some errors).
  - Its messages are fixed English text without the "what was opened where" hints the spec asks for.
  - We need a source tree with spans to map a schema's instance location back to a line and column.
  The parser is checked against `JsonDocument` on a corpus of valid and invalid inputs (`JsonSourceTests`) and
  parses 10 MB in well under 300 ms (Perf trait).
- **Core may reference pure libraries.** `DevTools.Core` now references `JsonSchema.Net` (no I/O, no UI). The rule
  is "no I/O and no UI in Core", not "no packages". Schemas are built with a fresh `SchemaRegistry` per build, so
  nothing is cached between schemas and a remote `$ref` is never fetched ("Remote $ref not supported"). draft-04 is
  refused with a message; draft-06 to 2020-12 work.
- **Validation off the circuit thread.** Each edit cancels the previous run (`CancellationTokenSource`) and runs
  the parse and schema check in `Task.Run`; a result for stale text is dropped. Above 10 MB the page stops validating
  live (Validate now still works) and the input is not saved.
- **Monaco's own JSON diagnostics are off** (`jsonDefaults.setDiagnosticsOptions({ validate: false })` in
  `codeEditor.js`), for every editor: they duplicated our errors with different wording and tried to fetch
  `$schema` URLs.
- **Shared editor additions** (usable by any tool):
  - `EditorMarker.Inline`: a short message drawn after the end of the line (Monaco decoration with
    `showIfCollapsed`), plus a tinted line and gutter mark per severity.
  - `CodeEditor.DebounceMs` (default 300) and `CursorChanged` (throttled to 100 ms).
  - `CodeEditor.Replaced`: the user replaced the whole text in one go (select all, then type, paste or delete),
    so a tool can forget the old file name. `codeEditor.js` also follows Monaco's auto-surround (`Ctrl+A` then `{`
    wraps instead of replacing) until the old text is typed over. Undo and redo do not count.
  - `InsertTextAsync`, `InsertAtCursorAsync`, `UndoAsync` (edits go through Monaco so `Ctrl+Z` works) and
    `FlushAsync` (the current text, reporting a pending edit first).
- **Files and clipboard through the page module.** `jsonValidator.js` reads files (picker and drop), checks size
  (50 MB), BOM and binary content, and keeps the bytes until .NET pulls them with `IJSStreamReference`, as the
  editor does for long text. `data-json-validator-ready` on `<html>` tells Playwright the page is wired.

## JSON Minifier decisions (v1.2.0, 2026-12-03)

- **Module shape.** The page is `DevTools.UI/Tools/JsonMinifier/` and the host adds it with `AddJsonMinifierTool()`.
  The formatter itself is shared, so it lives with the other JSON primitives: `JsonFormatter.Format(text,
  JsonFormatOptions, ct)` and its records (`JsonLayout`, `IndentStyle`, `JsonFormatOptions`, `JsoncReport`,
  `SizeStats`, `JsonFormatResult`) are in `DevTools.Core/Json/`, next to the Validator's `Format(text, indent)`
  that the same class still offers. Minifier-only logic (wording, size formats, saved-state records, the sample) is
  in `DevTools.Core/JsonMinifier/`. The Normalizer and Viewer will call the shared formatter.
- **Chars, not `Utf8JsonReader` + `ArrayBufferWriter<byte>`.** The spec suggested a byte-level writer; the formatter
  copies slices of the editor's UTF-16 string instead. It is still "byte-for-byte" in the sense that matters: no
  string, number or escape is decoded or re-encoded (`ü`, `89.0`, `\u00fc`, `\/` come out as written). Reasons:
  errors must come from the shared `JsonSource` parser (the spec's "same positions as v1.1.0"), and a UTF-8 round trip
  of a 10 MB string would add two copies for nothing. Whitespace runs are skipped with
  `IndexOfAnyExcept(SearchValues)` (SIMD), which brought a 10 MB pretty-printed input from 237 ms to under the
  200 ms budget in a Debug build (Perf test).
- **Two passes for valid input, three for JSONC.** The strict parse (no tree) validates and finds the first error;
  only when it fails is the text parsed again with comments and trailing commas allowed. If that succeeds, the
  callout offers Strip, and a small scanner counts comments and trailing commas. Sort keys asks the parser for the
  source tree and writes from it; otherwise the writer streams over the text.
- **Sort keys** orders object members by their decoded key with `StringComparer.Ordinal`, using LINQ's stable
  `OrderBy`, so duplicate keys keep their order. Keys are written raw: `"b"` sorts as `b` but stays `"b"`.
- **Large inputs.** The editor debounce stays at 150 ms; above 10 MB the page waits another 850 ms (1 s in all)
  before formatting and says so in the status bar. Above 50 MB nothing is formatted. Inputs over 10 MB are not saved
  (the tool state store refuses them).
- **Output editor.** A read-only `CodeEditor` whose new `WordWrap` parameter is on while minifying. Its text goes
  .NET → browser through the normal `setValue` call: the 32 KB SignalR cap only applies to browser → .NET messages
  (which is why input text is still pulled as a stream).
- **Download.** `jsonMinifier.js` downloads through a blob link in the browser. In the desktop window
  (`AppChannel.Desktop`) it first tries the File System Access API (`showSaveFilePicker`), which WebView2 supports and
  which shows a save dialog; where that API is missing (WKWebView on macOS) it falls back to the blob link. Whether
  WKWebView in Photino saves that download is still to check on a Mac.
- **Shortcut conflicts** (spec note): the shell calls `preventDefault` for every bound chord, so `Ctrl+S` downloads
  instead of saving the page (both `Ctrl+S` and `Ctrl+Shift+C` checked from inside the editor in a Chromium tab). As
  with the Validator, a browser with its developer tools open may still take `Ctrl+Shift+C` for the element inspector; the desktop window and the palette's "Copy output" always work. The mode keys moved from the mockup's
  `Mod+Alt+M` / `Mod+Alt+P` to `Alt+Shift+M` / `Alt+Shift+P`: on Windows another app had registered `Ctrl+Alt+M` as a
  system-wide hotkey (`RegisterHotKey`), so Windows never delivered it to the window, and ⌘⌥M is "Minimize all" on
  macOS. `Mod+Shift+M` was not an option because `Ctrl+Shift+M` is the editor keymap's "Go to matching brace".

## JSON Normalizer decisions (v1.3.0, 2026-12-04)

- **Module shape.** Same as the Validator and Minifier: `DevTools.Core/JsonNormalizer/` (`KeyCaseConverter`,
  `JsonKeyNormalizer`, models, persisted state, samples, UI text) and `DevTools.UI/Tools/JsonNormalizer/` (tool,
  registration, page, interop copied from the Minifier's), with its own `json-normalizer.css` and `jsonNormalizer.js`.
  The only shell change is the `AddJsonNormalizerTool()` line in `DevToolsHost`.
- **Parser.** The spec sketches `Utf8JsonReader`; like v1.2.0 the Normalizer uses the shared `JsonSource` tree on the
  UTF-16 text instead, so key positions are line/column in the editor's own text and values are copied as slices,
  never decoded. Escaped keys (`"userId"`) are unescaped to convert and re-quoted with `QuoteKey`.
- **Splice, not re-serialise.** Without Sort keys the output is the input with only the renamed key tokens replaced,
  so whitespace, key order and values stay exactly as typed. Nodes are numbered in text order, so one
  pass in node order builds the output and both the input and output positions of every rename (a running shift per
  line); no sort is needed.
- **Sort keys** renames first and then runs `JsonFormatter.Format(Pretty, SortKeys)` (v1.2.0). The pretty-printer's
  indent is the input's detected indent mapped to 2 spaces, 4 spaces or a tab (anything else becomes 2). Output
  positions then come from walking the input and output trees side by side.
- **Collisions.** Within one object, keys whose new names clash are found pairwise for 16 members or fewer, and with a
  hash set above that. The rule then decides: keep the first or the second and suffix the others (`_2`, `_3` … in
  snake_case, `2`, `3` … in camel/Pascal, skipping names already taken), leave the colliding keys unrenamed (the
  output is mixed case), or Fail (no output, only the collision list). Keys already in the target case count as
  renamed-to-themselves, so `userId` + `user_id` collide in snake_case.
- **Shared editor change.** `CodeEditor` gained a `Highlights` parameter (`EditorHighlight(Line, Column, EndColumn,
  ClassName)`), drawn as inline Monaco decorations in their own collection. The Normalizer uses it for the dotted
  underline under renamed keys (capped at 20 000). Markers and highlights are re-sent after .NET replaces the text,
  because `setValue` clears them.
- **JsonPaths** gained `Property(parent, name)` and `Index(parent, i)` so paths in the rename table use the same
  `$.a.b[0]` / `$['first name']` form as the Validator's errors.
- **Sample.** `users-export.json` is 1.8 KB (4 users, 38 renames, 1 collision), not the mockup's 6.1 KB: the mockup
  number was illustrative, and the tests check the real size.

## Base64 decisions (v1.4.0, 2026-12-05)

- **Module shape.** `DevTools.Core/Base64/` (`Base64Codec`, `ContentSniffer`, `ByteSize` + `HexDump`,
  `Base64Converter`, saved state, wording, the sample) and `DevTools.UI/Tools/Base64/` (tool, registration, interop,
  page), with its own `base64.css` and `base64.js`. The only shell change is the `AddBase64Tool()` line in
  `DevToolsHost`. No shared editor code changed: the dimmed `data:` prefix reuses `CodeEditor.Highlights` with a class
  from the tool's stylesheet.
- **Decoder.** One pass with `IndexOfAnyExcept(SearchValues)` copies runs of alphabet characters into a pooled buffer,
  skips whitespace and stops at the first other character. `-` `_` are then mapped to `+` `/`, padding is rebuilt and
  `Convert.TryFromBase64Chars` does the decoding. Line and column are only worked out when there is an error. `=` is
  accepted only at the end (at most two); anywhere else it is the invalid character.
- **`ConvertResult` / `DecodeResult` are closed unions** (abstract record, private constructor, nested sealed
  records). The spec's `DecodeResult.Ok` gained two init-only properties (`DataUriPrefixLength`, `Base64CharCount`).
- **Guessing the direction.** `LooksLikeBase64` needs 8 Base64 characters, a valid length and no spaces inside a line,
  so a sentence is never taken for Base64. A direction the user picks on the empty page is kept (the spec's "never
  overridden" rule, applied to the empty state too).
- **Bytes travel as streams both ways.** Browser → .NET with `IJSStreamReference` (as in the JSON tools). .NET →
  browser with `DotNetStreamReference`: the decoded bytes become a `Blob` in `base64.js`, and its object URL feeds the
  preview (`<img>` on a checkerboard, `<iframe>` for a PDF), Download and Copy image. They are only sent when a preview
  or a download needs them, from `OnAfterRenderAsync` (no JS interop while prerendering).
- **What is rendered from decoded content:** images (through `<img>`, where an SVG cannot run scripts) and PDFs only.
  HTML or anything else is never put in a frame; it gets Hex and Text views. The type comes from the content sniffer,
  never from a `data:` prefix.
- **Large inputs.** A Base64 input of more than 2,000 lines or 512 KB that arrives from outside the editor (file,
  Paste button, sample, restore) is shown as its first lines, read-only, with "… N more lines folded for speed — show
  all"; the whole text is still what gets decoded. Encoded output and decoded text are cut at 512 KB in the editor;
  Copy, Download and Use output as input use all of it. Hex shows the first 64 KB.
- **Persistence.** `options` always; `input` only as text up to 1 MB. For a longer text, or a file being encoded, only
  the name and size are stored, for "Restored options · last input (12.3 MB) was too large to keep".
- **Deviations from the spec and mockup.**
  - The mockup's "94 B → 126 chars" for the JWT payload is illustrative: the payload it shows is 89 B → 119 chars.
  - The dropzone says "Drop to encode the file": a browser does not reveal file names before the drop.
  - `Mod+S` in Encode mode shows a hint; Download is for decoded files, as its palette label says.
  - Copy on a decoded result copies the image (preview), the text, or — for other bytes — the hex dump.
  - The empty state's type box is the input editor itself (small, with the placeholder), not a separate textarea: a
    paste into a Blazor-bound textarea would hit the 32 KB SignalR limit.
- **Not checked yet:** PDF preview inside WKWebView (macOS desktop). The spec's fallback, bundled pdf.js, is not built;
  without a working preview the Hex and Text views and Download still work.

## UUID Generator decisions (v1.5.0, 2026-12-05)

- **Module shape.** `DevTools.Core/Uuid/` (`UuidGenerator`, `UuidFormatter`, `UuidDecoder`, `UuidText` wording,
  `UuidOptions` saved state, the spec's types in `UuidTypes.cs`) and `DevTools.UI/Tools/Uuid/` (tool, registration,
  interop, page, `UuidTimeText`), with its own `uuid.css` and `uuid.js`. The only shell change is the `AddUuidTool()`
  line in `DevToolsHost`; the registration also `TryAdd`s `TimeProvider.System`.
- **v7 ordering.** Each UUID reads the clock when it is made; the batch is then sorted by its `"D"` string (RFC byte
  order). Within a batch the order is strict; across batches only the millisecond orders them (no RFC 9562 counter).
- **Decoder.** One pass over the trimmed input after stripping `urn:uuid:`, `Guid.Parse("…")`, `{…}`, `"…"`, `'…'` and
  `(…)` (nested up to four layers). Every character other than `-` takes a hex digit's place, which is why the
  mockup's error value "has 31 hex digits" although one of the 31 is the `g`. At most three bad characters are named,
  then "N more characters are not hex digits". Hyphens must be all four in 8-4-4-4-12 places, or none. Positions are
  1-based in the trimmed input, wrap included. Bits are read from the hex text, never from `ToByteArray()`.
- **Quoting in Copy all.** Comma + quotes and JSON array quote each item with JSON/C#/Go escaping (`\"`), so
  `Guid.Parse("…")` items stay valid inside a JSON array; items the `"…"` wrap already quoted are not quoted again.
- **Count.** Typing validates (error style, Generate disabled); committing the value (Enter, blur, spinner)
  regenerates. The empty state's primary **Generate** makes one UUID and sets the count to 1.
- **Validate many.** `.txt`: every non-empty line; `.csv`: every non-empty cell (RFC 4180 quotes). A first CSV row
  made only of words (`id,name`) is taken as a header and skipped. It runs on the thread pool. The file is read in
  the browser and streamed to .NET (`IJSStreamReference`); its type and the 5 MB limit are checked in `uuid.js`
  before reading. The result replaces the single-decode view until the field is edited.
- **Persistence.** `options`, `list` (the UUIDs as `"D"` strings, up to ~370 KB) and `decodeInput` (up to 1,024
  characters), 500 ms after a change and on leaving the page.
- **Deviations from the spec and mockup.**
  - Local time shows the UTC offset, "10:41:17.204 local (UTC+01:00)", not a zone abbreviation like "CET": .NET has
    no reliable abbreviation on every OS (Windows calls that zone "W. Europe Standard Time").
  - `rand_b` is shown as the 15 hex digits after the variant digit (`a1f5d2e8b7c6a03`), as the spec's rule says; the
    mockup's `1f5d2e8b7c6a03` dropped one more digit.
  - The layout bar for v1 and v6 colours the `time_hi` digits after the version as timestamp too, and its legend says
    "60-bit timestamp (100 ns since 1582)" and "clock sequence + node". Other versions (3, 5, 8) say "other bits".
  - When the decode input is invalid the status bar shows "✕ Decode input is not a UUID" instead of the generated
    count, as the mockup's error state does.
  - A **Clear** button in the top bar (as in the other tools) next to the palette action.
  - The empty state's buttons are swapped (user decision, 2026-12-05): the primary button is **Generate** (one UUID,
    and Count becomes 1), the secondary is **Generate 25** (the current count, `Ctrl+Enter`). The secondary is
    hidden when the count is 1 (it would do the same) or invalid.

## Regex Checker decisions (v1.6.0, 2026-12-06)

- **Module shape.** `DevTools.Core/RegexChecker/` (`RegexRunner` — run, C# line, CSV, backtracking hint;
  `PatternScanner` — a light scanner for groups, classes and quantifiers; `RegexText` wording and `TextPositions`;
  `RegexState` limits and saved state; `RegexSamples`; the spec's types in `RegexModels.cs`) and
  `DevTools.UI/Tools/RegexChecker/` (tool, registration, interop, page), with its own `regex.css` and `regex.js`. The
  only shell change is the `AddRegexCheckerTool()` line in `DevToolsHost`.
- **Shared editor additions.** `CodeEditor` gained `SingleLine`, `Placeholder` and `FocusHighlights` parameters and
  `RevealRangeAsync` / `InsertSnippetAsync`; `codeEditor.js` registers the `dotnet-regex` Monarch language and keeps
  decorations per layer. The other editors are unchanged (all new parameters default to off).
- **Running.** Every change of pattern, options, timeout, replacement or text starts a run on the thread pool and
  cancels the previous one; only the latest run's result is shown. The engine is .NET's own `Regex` with the chosen
  timeout (100, 250 — default — 1,000 or 5,000 ms). At most 10,000 matches are listed and highlighted; the run
  still counts them all, and the badge then reads "10,000+ matches" with "Showing first 10,000 of N" under the table. The pattern is limited to 10,000
  characters, the text to 5 MB.
- **Errors.** `RegexParseException.Error` and `Offset` are mapped to the spec's wording; an unclosed group names its
  opener and position. NonBacktracking with a construct it does not support, or with RightToLeft / ECMAScript, shows
  the engine's reason as a syntax error for the whole pattern.
- **Backtracking hint.** On a timeout the scanner looks for a quantified group whose body is a single quantified atom
  (`(a+)+`, `(\d*)*`, `([a-z]+)*`). The callout names it and offers: atomic group (`(?>a+)+`), simplify (`a+` with
  the combined minimum), NonBacktracking, and a longer timeout. Bodies with alternation or several atoms get the
  timeout text and the generic fixes only.
- **Persistence.** `state` (pattern, options, timeout, replacement, replace panel open, selected match) and `text`
  (the test text up to 1 MiB, its source name and how many characters were not kept), 500 ms after a change and on
  leaving the page.
- **Deviations from the spec and mockup.**
  - `BacktrackingHint.Simplified` is nullable: there is no safe single-quantifier rewrite when the outer quantifier
    can be zero and the inner one needs more than one (`(a{2,})*`).
  - All listed matches (up to 10,000) are decorated, not only the visible lines ±200: Monaco handles that count
    without lag, and a scroll then never shows unhighlighted text.
  - The saved text also stores `skippedChars`, so the restored banner can say the text was cut.
  - A file can be dropped anywhere on the page, not only on the test-text editor.
  - **Paste** (`Ctrl+Shift+V`) replaces the whole test text and sets its source to "clipboard"; a blocked clipboard
    shows a toast that points to `Ctrl+V` in the editor.
  - Timeout choices read "100 ms", "250 ms", "1 s", "5 s".
  - The empty state is shown whenever the test text is empty (with or without a pattern), and its textarea hands the
    first typed text to the editor.
  - A **Clear** button in the toolbar (as in the other tools).
  - The CSV header names unnamed groups `$1`, `$2` …, the way the replacement syntax refers to them.

## Mermaid Editor decisions (v1.9.0, 2026-12-06)

- **Module shape.** `DevTools.Core/Mermaid/` (`MermaidSource` — kind detection, templates, snippets, Markdown block
  extraction, positions; `MermaidErrors` — mermaid's parse errors into the editor's wording; `DiagramNames` and
  `RelativeTime`; `MermaidText` wording; `MermaidState` limits and saved state; the spec's types and
  `IDiagramRepository` in `MermaidModels.cs`), `DevTools.Data/SqliteDiagramRepository.cs` with the `AddDiagrams`
  migration, and `DevTools.UI/Tools/Mermaid/` (tool, registration, interop, page) with its own `mermaid.css`,
  `Scripts/mermaid-interop.js` and `Scripts/mermaidLanguage.js`. The only shell change is the `AddMermaidTool()` line in
  `DevToolsHost`; `codeEditor.js` registers the `mermaid` Monarch language next to the others.
- **mermaid is bundled, never fetched.** `mermaid` 11.17.2 and `jspdf` 4.2.1 are pinned exactly in `package.json`
  and built by Vite as a second entry (`dist/mermaid-interop.js`, diagram types as lazy chunks), so the desktop app
  works offline. mermaid 12 exists but changes the configuration API; moving to it is its own change.
- **Rendering.** `mermaid.render` runs one render at a time (a promise queue) with `securityLevel: 'strict'`,
  `maxTextSize` 200,000 and `maxEdges` 2,000, 250 ms after the last keystroke. **`htmlLabels: false`**, so labels are
  SVG `<text>`, not `<foreignObject>` HTML: the SVG can then be drawn on a canvas for PNG/PDF without tainting it, and
  the exported SVG opens in tools that ignore foreignObject. Checked with all six templates (no foreignObject).
- **"Match app" theme.** mermaid's `base` theme with `themeVariables` read from the app's CSS tokens, for the current
  app theme. A `MutationObserver` on `<html data-theme>` re-renders diagrams set to Match when the app theme changes.
- **Errors.** mermaid's Jison parsers report the line where they noticed the problem (often the line after an
  unclosed bracket). `MermaidErrors.Describe` looks back up to 3 lines in flowcharts for a node shape that was never
  closed and points at its end, so the mockup's case reads "Parse error on line 7: expected “}” to close node
  `F{Payment OK?`" at Line 7, Col 22 (verified in the browser). Other errors keep mermaid's line and get a short
  sentence ("unexpected end of line"). The last good SVG stays on screen, dimmed, under a "Showing previous preview" badge.
- **Pan and zoom are pure JS.** A CSS transform on the stage (wheel/`Ctrl+wheel` zoom at the cursor, drag, arrow keys);
  .NET only hears the zoom level, throttled to 100 ms, for the label and status bar. No round trip per mouse move.
- **Storage.** Saved diagrams are rows in a new `Diagram` table (name unique ignoring case via `COLLATE NOCASE`, theme
  as lower-case text). A name clash on save comes back as `DiagramSaveResult.NameTaken` (SQLite error 19 caught in
  the repository), not an exception. The working copy (unsaved edits) is tool state, 1 s after a change:
  `draft:<id>` per saved diagram and `draft:new` for one never saved; `ui` holds the open diagram, split, drawer, narrow
  tab and which diagrams have drafts.
- **Deviations from the spec and mockup.**
  - `Diagram` is a class in Core (EF maps it directly), like the tracker's `Item`, not a separate entity type.
  - `MermaidUi.DraftIds` was added, so the drawer can mark diagrams with unsaved edits without reading every draft.
  - An unsaved new diagram is listed at the top of the drawer as a pseudo row, so it can be reopened after opening a
    saved one.
  - Inserting a snippet shows "Inserted … snippet" (the spec's toast names templates only).
  - **PDF is a raster**: jsPDF embeds the 2x PNG on a page the size of the diagram (the spec's fallback). svg2pdf was
    not tried; text in the PDF is therefore not selectable.
  - The exported SVG starts with an XML declaration (spec: "XML header"); the smoke test checks that the root element
    after it is `<svg`, which is what the spec's "file starts with `<svg`" means.
  - Page dialogs (export, Markdown block picker) use `.mm-overlay`, not the shell's `.overlay`: the shell treats an
    open `.overlay` as its own modal and would take `Esc` and block the page's keys.
  - `+` zooms in through the canvas's own key handler; `=`, `-` and `Shift+0` are tool shortcuts.

## Spike results (v0.1.0)

The throwaway spike code was removed before the repository went public; it stays in the private repository's history (`spikes/`). All three spikes passed on Windows and macOS (2026-12-02).

**Spike 1 — webview + microphone. Windows: pass (2026-12-02).** Photino.NET **4.0.16** (newer than the Jan 2025 release assumed in planning) on WebView2, page served by in-process Kestrel at `http://localhost:<free port>` (`ListenLocalhost`, so IPv4 and IPv6 loopback both work). With `SetMediaStreamEnabled(true)` + `SetGrantBrowserPermissions(true)`, `getUserMedia` succeeded with no prompt, `isSecureContext` was true, audio arrived (48 kHz mono) and `AudioWorklet` is available. Finding: Photino sets `navigator.userAgent` to `"Photino WebView"`, so the Ctrl/⌘ label logic must get the platform from the host (`RuntimeInformation`) rather than sniff the user agent. Main must be `[STAThread]`. **macOS: pass (2026-12-02),** MacBook Pro, run unbundled with `dotnet run` (the microphone permission is borrowed from the terminal). WKWebView at `http://localhost:<port>` is a secure context, `getUserMedia` succeeded with the built-in microphone (48 kHz), audio arrived (peak RMS 0.0028) and `AudioWorklet` is available. The user agent is also `"Photino WebView"`. One harmless AppKit log line (`NSMapGet: map table argument is NULL`). Still to check in the packaged `.app`: `NSMicrophoneUsageDescription` in `Info.plist`. **Decision: Photino.NET is the desktop shell; the Avalonia and browser-launcher fallbacks are not needed.**

**Spike 2 — unsigned Velopack install + update. Windows: pass (2026-12-02), local feed.** `vpk` 1.2.161 + `Velopack` 1.2.161. `vpk pack` produced Setup.exe (44.5 MB), full packages (37.3 MB, self-contained console app) and a 0.1 MB delta. `Setup.exe --silent` installed 0.0.1 to `%LOCALAPPDATA%\DevToolsSpike2` in 1.2 s with no admin prompt; `CheckForUpdatesAsync` → `DownloadUpdatesAsync` → `ApplyUpdatesAndRestart` relaunched as 0.0.2 within ~2 s. Not covered: SmartScreen on a downloaded (Mark-of-the-Web) Setup.exe, and the private-repo `GithubSource` + token path. Both are proved by the first real v0.1.0 → v0.1.1 release (user decision, 2026-12-02). `vpk pack` only targets the OS it runs on, so the macOS package has to be built on `macos-latest`. **macOS: pass (2026-12-02),** local feed, osx-arm64. The Portable zip was unzipped into `~/Applications`, which counts as installing it. `UpdateMac` swapped the whole `.app` bundle in about 1 s and relaunched it with `open -n`, and the relaunched app reported 0.0.2. Packages are cached in `~/Library/Caches/velopack/<id>` and the updater log is in `~/Library/Logs/velopack_<id>.log`. The harmless "failed to wait for process … continuing" warning only means the app had already exited. Gatekeeper on a downloaded (quarantined) bundle is not covered yet; the first v0.1.0 release covers it.

**Spike 3 — browser PCM → Whisper.net. Windows: pass (2026-12-02).** `Whisper.net` + `Whisper.net.Runtime` 1.9.1 (CPU). Input is confirmed as 16 kHz mono `float[]`, posted as raw little-endian float32 (`application/octet-stream`, 4 bytes/sample ≈ 1.9 MB for 30 s) with no WAV header and no ffmpeg. `ggml-base.bin` is 141 MB. On an i7-12700F (20 threads) 30.7 s of speech took **2.2 s** (real-time factor 0.07, end-to-end HTTP round trip 2.3 s); model load 0.15 s. The transcript was accurate apart from "poll request" for "pull request". The page asks for `new AudioContext({ sampleRate: 16000 })` and falls back to linear resampling if the browser ignores it. **macOS: pass (2026-12-02),** Apple Silicon, 12 cores, macOS 26.5. The same text spoken by `say` (25.9 s) was transcribed in **0.68 s** (real-time factor 0.026) with the same transcript quality. Model load took 8.2 s on the first run. The likely cause is the runtime using Metal on Apple Silicon and compiling its GPU shaders on first load, which would also explain the fast transcription. **Decision for v1.0.0:** load the Whisper model once in the background (at startup, or when the capture bar first appears), not on the first voice capture, and show "Preparing voice…" until it is ready.

## Not yet verified

Confirm during the v0.1.0 spikes; these came from memory or thin documentation:

- Code editor keys on the macOS desktop app (⌘D, ⌘⌫, ⌥↑, ⌘L, ⌘Z …) with the new user agent: checked on Windows only so far.
- Microphone capture inside the packaged macOS app. v1.0.0 adds `NSMicrophoneUsageDescription` through `vpk pack --plist`, but no packaged build has been tried on a Mac yet: check that the prompt appears and that the Daily Tracker records.
- v1.0.0 with real providers: Claude, OpenAI and Azure AI Foundry keys, **Test connection**, and the evaluation set (`DEVTOOLS_EVAL_PROVIDER`, `DEVTOOLS_EVAL_MODEL`, `DEVTOOLS_EVAL_KEY`, plus `DEVTOOLS_EVAL_ENDPOINT` for Azure). Only the scripted fake model has run.
- ~~v1.0.4 against a real Ollama server~~ — confirmed 2026-12-03 with Ollama 0.40.19 and qwen3:8b on an RTX 3060: presets, Refresh models, Test connection (✓ tool calling; 11.6 s thinking on, 1.0 s off), the 404 and "not running" errors, and the evaluation set (19/20 thinking on, 17–18/20 off). Still to check: LM Studio's own server, and a capture typed into the real tracker page (the evaluation set ran captures through the real services on an in-memory store).
- v1.0.0 voice end to end: microphone picker, level meter, a real Whisper model download and a recording. Covered by unit tests with fakes only.
- Unsigned or ad-hoc-signed macOS install and update with Velopack, from a real (downloaded, quarantined) release.
  The unsigned 1.0.1 Portable zip was reported "damaged" by Gatekeeper on the user's Mac (2026-12-03), which led to
  ad-hoc signing in v1.0.2. Still to check with the 1.0.2 release: Open Anyway launches it, the microphone prompt
  appears, and the in-app update to the next version works. Not yet proven on CI: that codesign accepts vpk's
  `--timestamp` with an ad-hoc identity (the verify step in `release.yml` fails the release if it does not).
- ~~The release workflow end to end~~ — confirmed 2026-12-03:
  - **Workflow:** the v0.1.2 run passed every job. `vpk upload github --merge` found the draft, and `vpk pack` on
    `macos-latest` produced the `.pkg`, the zip and the update packages. The image was pushed to GHCR as `0.1.2`,
    `0.1` and `latest`.
  - **Deltas:** `vpk download github` fetched the previous build, so the release also has delta packages
    (about 0.3 MB against 66 MB full).
  - **Release numbering:** there is no v0.1.0 release (its tag and releases were deleted while fixing the
    workflow). The first releases are 0.1.1 and 0.1.2.
- ~~In-app update from a private GitHub repository on Windows~~ — confirmed 2026-12-03 by the user:
  - Installed 0.1.1 from its GitHub Release `Setup.exe`.
  - Pasted a fine-grained token (Contents: read-only on `xyxdotdev/toolbox`) in Settings → Updates.
  - **Check for updates** downloaded 0.1.2 and showed the banner, and **Restart to update** relaunched as 0.1.2.
  - This proves `GithubSource` with a token against private release assets.
- ~~SmartScreen on a downloaded (Mark-of-the-Web) Setup.exe~~ — confirmed 2026-12-03 by the user: the unsigned
  installer shows the "Windows protected your PC" warning, and **More info → Run anyway** installs it, as the README
  says. Code signing would remove the warning; it is not planned for v0.1.x.
- macOS install from the release (`xyxdotdev.DevTools-osx-Setup.pkg`, Gatekeeper / "Open Anyway") and the in-app
  update 0.1.1 → 0.1.2 on a Mac: not done yet.
- `docker build` / `docker run` of the image: not run locally (Docker Desktop did not start). CI's `docker` job builds it on every PR. The published web app was checked with the container's environment variables (Docker channel, `/health`, Settings → Updates).
- ~~Whisper.net input format and `base` model size~~ — confirmed by spike 3: 16 kHz mono `float[]`, 141 MB.
- ~~Exact `vpk` flags~~ — checked against `vpk` 1.2.161: `pack -u <id> -v <ver> -p <dir> -o <out> --mainExe <exe>`, `download github --repoUrl --token`, `upload github --repoUrl --token --publish [--releaseName --tag]`.
