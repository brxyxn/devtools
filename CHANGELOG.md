# Changelog

Every release of DevTools. The newest version comes first; each version matches a row of
[docs/ROADMAP.md](docs/ROADMAP.md) and a `vX.Y.Z` tag. The release workflow copies a version's section into its
GitHub Release and into the update package, so write it for the person installing the update.

Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/). Versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [1.15.3] - 2026-12-10

DevTools is now open source, under the MIT License. Bug reports, ideas and pull requests are welcome: see
[CONTRIBUTING.md](CONTRIBUTING.md).

### Removed

- **The GitHub token field in Settings → Updates.** The repository is public, so updates no longer need a token. A
  token saved by an earlier version is deleted from this device the first time the app checks for updates.

### Changed

- **DevTools has a new home: [github.com/brxyxn/devtools](https://github.com/brxyxn/devtools).** Releases, updates
  and the Docker image (`ghcr.io/brxyxn/devtools`) come from there now. Installed copies of 1.15.2 or earlier look
  for updates in the old place, so install this version once from the new Releases page.
- The "No release found" update message no longer asks for a GitHub token.

## [1.15.2] - 2026-12-10

A bug fix for the Mac app.

### Fixed

- **Quitting the Mac app no longer shows a crash report.** After you had used voice in the Daily Tracker, quitting
  with ⌘Q, the app menu or the Dock made macOS report that DevTools quit unexpectedly. The app now shuts down
  properly when you quit, and frees the voice model before it exits, also when you close the window or restart to
  install an update.

## [1.15.1] - 2026-12-10

A security update, and the first update since 1.12.0: versions 1.13.0, 1.14.0 and 1.15.0 were never published, so
this update also brings their changes: time tracking per task, desktop window shortcuts and more. See the
[full changelog](https://github.com/brxyxn/devtools/blob/main/CHANGELOG.md) for each of them.

### Security

- **Fixed a denial-of-service weakness in ASP.NET Core**
  ([CVE-2026-136568](https://github.com/advisories/GHSA-rqwp-67g9-2w53)), which DevTools is built on. DevTools now
  uses ASP.NET Core and EF Core 10.0.16, where it is fixed.

### Fixed

- **A sent message no longer comes back as a draft in the Daily Tracker.** If you paused for half a second before
  pressing Enter, the draft could still be saving while the message was sent, and on a slow disk the saved draft
  won: the next time you opened the Tracker, the message you had already sent was back in the box.
- **The JSON Validator no longer restores an older version of your text.** Changes are saved half a second after
  you stop typing. On a slow disk, a save could still be writing when the next one started, and the older one could
  finish last, so reopening the tool showed what you had a moment earlier.
- **Decoding a PDF in the Base64 tool no longer downloads a file you didn't ask for.** In a browser that downloads
  PDFs instead of showing them (for example Chrome with **Download PDFs** turned on), the preview downloaded the PDF
  under a random name such as `dfc2a116-….pdf` each time it appeared. The preview now says there is no preview, and
  **Download** saves the file with its name as before.

## [1.15.0] - 2026-12-09

Time tracking in the Daily Tracker: see how long each task really takes, and set an estimate to beat.

### Added

- **Time tracking per task**, off by default: turn on **Settings → Time tracking → Track time per task**. Time counts
  while a task or ticket is **Doing**; To do and Blocked pause it, Done stops it. Several tasks can run at once, and the
  clock keeps counting while the app is closed. Turning the switch off stops every clock and keeps what was recorded.
- **Time chips on Today** show today's time on each task (a dot while it runs), and the day heading adds
  "· Xh tracked". Hover a chip for today, total and estimate.
- **Edit time** (`T`, or click a chip): set today's time by hand (`1h 30m`, `90m` or `1:30`) and the task's estimate,
  with progress and the sessions of the day. Every change can be undone.
- **Estimates as a challenge.** An optional whole-task estimate in the item editor (and from the Assistant: "about
  30 min"). The chip turns amber when you go over and green with ✓ when you beat it, and the Done toast says by how
  much.
- **A Time tab** with a week report: time per task per day, day and week totals, how many estimates you beat, and
  previous/next/this week (also in the command palette). Click a cell to correct that day.
- Tasks still **Doing** from an earlier day move to today automatically, at startup and at midnight.

### Fixed

- The performance tests (10 MB JSON, Base64, diff and UUID budgets) no longer fail at random on a busy machine or in
  a Debug build. They now all measure the same way: one at a time, after a warm-up run, keeping the best of up to five
  runs, with three times the budget in Debug builds. A real slowdown still fails them.

## [1.14.0] - 2026-12-09

The desktop window now behaves like an app, not a browser: browser shortcuts are off, and `Ctrl+N` makes something new.

### Changed

- **Browser shortcuts are off in the desktop window.** `Ctrl+P` (print), `Ctrl+F` / `F3` / `Ctrl+G` outside an editor
  (find), `F5` / `Ctrl+R` (reload), `Alt+←` / `Alt+→` and the mouse's back and forward buttons (history), `Ctrl+W`,
  `Ctrl+S` / `Ctrl+O` where the tool doesn't use them, `Ctrl+U`, page zoom (`Ctrl+=`, `Ctrl+-`, `Ctrl+0`) and `Ctrl+H`
  now do nothing. Before, a stray `F5` reloaded the window and `Alt+←` left the tool. Every DevTools shortcut still
  works, and inside the code editors `Ctrl+F`, `Ctrl+H`, `Ctrl+G` and `F3` still find, replace and go to a line. On
  macOS the same keys with `⌘`; `⌘Q`, `⌘H` and `⌘M` stay with macOS. In a browser tab nothing changes.

### Added

- **`Ctrl+N` (`⌘N`) for New in the desktop window.** In the Mermaid Editor it makes a new diagram; in the Daily
  Tracker it starts a task without AI, even while you are typing in the Assistant's message box. `Alt+N` and `N` keep
  working. The drawer's **+** tooltip, the Tracker's "Add a task without AI…" row and the command palette show
  `Ctrl+N` in the desktop window; a browser tab keeps `Alt+N` and `N`, because browsers keep `Ctrl+N` for a new window.
- **A "Desktop window" column in Keyboard shortcuts (F1)**, in the desktop app only, with the New shortcut and the list
  of browser shortcuts that are off.

### Known limits

- `Ctrl` + mouse wheel can still zoom the page in the desktop window (only the zoom keys are blocked).

## [1.13.0] - 2026-12-09

The sidebar toggle now lives in the top bar, always in the same place, so a collapsed sidebar can be opened again
with the mouse.

### Changed

- **One sidebar button, at the start of the top bar**, left of the page title, on every page. In a wide window it
  collapses the sidebar to the icon rail and expands it again; in a narrow window it opens the navigation drawer. Its
  tooltip says what a click will do — "Collapse sidebar", "Expand sidebar" or "Open navigation" — with the shortcut
  next to it (`Ctrl+B`, `⌘B` on macOS). Before, the collapse button sat in the sidebar's head and disappeared once
  the sidebar was collapsed, leaving `Ctrl+B` as the only way back, and narrow windows had a separate ☰ button.
- **A tidier icon rail.** The collapsed sidebar keeps the logo centred, and each group's label becomes a short line,
  so the tool icons sit close together.
- **A × in the navigation drawer.** In a narrow window the drawer has its own close button; closing it (×, `Esc`, a
  click outside it) puts the keyboard focus back on the top bar button.

## [1.12.0] - 2026-12-08

When a message is unclear, the Assistant asks before it changes anything — one question at a time, with answers to
click or your own words.

### Added

- **Follow-up questions.** If a guess could create or change the wrong thing ("add a ticket for the payment retries
  bug" — which project?), the Assistant asks first instead of guessing. You see how many questions there are up front
  ("I have 2 quick questions before I change anything"), then one card at a time: "Question 1 of 2", the question, and
  two to four answers to click, built from your open items and ticket keys where it can. Each answer shows as a small
  bubble that names its question, then the next card follows. After the last answer the same message continues and
  makes its changes, as usual (and can still be stopped).
- **Answer your way.** Click an option, type your own answer in the message box and **Send**, or **Skip** a question
  (the Assistant then uses its best judgement). From an empty message box, `↑` moves into the options, `↑` / `↓` move
  between them and back to the box, and `Enter` picks one. There are no number keys: `Alt+1`–`Alt+0` stay "go to tool".
- **Cancel with `Esc`.** `Esc` (or the "Esc cancel" hint under the box) cancels the questions: nothing more is
  changed, and your message comes back to the box to rephrase, like a stopped reply. If something was already changed
  before the question, the Roll back / Keep it card from 1.11.0 appears.
- In a narrow window, the floating Assistant button shows its dot while a question waits.
- The Assistant asks at most twice per message; a third time it is told to act on what it has. "Plan my day" never asks.
- REST API: `GET /api/captures/{id}` shows a capture's `questions` and `answers`; `POST /api/captures/{id}/answers`
  answers them (202; 409 when nothing is waiting; 400 when the answers don't fit). `POST /api/captures/{id}/stop`
  also cancels waiting questions. Captures have a new `Waiting` state.

### Changed

- While a question waits, the message box answers it (its placeholder says "Type your own answer…"); to send something
  else, cancel the questions first.
- Later messages of the day remember the questions and your answers, so "it" still refers to the right thing.

### Fixed

- **`Esc` right after starting a voice recording** now cancels the recording, as it should. Pressed in the first moment,
  while the microphone was still starting, it could stop the Assistant's running reply instead, or end the recording
  and transcribe it instead of cancelling it.
- The Daily Tracker browser tests no longer depend on the order they run in. They share one app and one day, and since
  1.10.0 the Assistant panel shows the whole day, so two tests counted cards and rows left by other tests. Each test
  now checks only its own message and its own items, and waits until nothing it started is still running. This fixes
  the failed 1.11.0 release build (and CI on the same commit).

## [1.11.0] - 2026-12-08

Sent a message too soon, or with a typo? Stop the Assistant's reply, undo what it already did, fix the text and send
it again.

### Added

- **Stop a reply.** While the Assistant works, **Send** turns into **Stop**, and `Esc` stops it from anywhere on the
  Daily Tracker page, the message box included. `Esc` still closes the command palette, Settings or a dialog first,
  and still cancels a recording. A message waiting behind another one can be stopped too; it never reaches the AI.
  The palette lists **Stop the Assistant's reply** while a reply runs.
- **You decide what happens to changes already made.** A stopped reply keeps what it streamed so far. If it already
  changed something, a card asks "Roll it back so you can resend a corrected message from a clean state?":
  **Roll back** undoes those changes (each card shows struck through, with Redo); **Keep it** leaves them, each with
  its Undo. The answer is saved, so a reload doesn't ask again. If nothing was changed, the message just says
  "Stopped". A delete that was still waiting for your confirmation is cancelled (the item is kept).
- **Your message comes back.** The stopped message's text returns to the message box, ready to fix and send again
  (a voice message comes back as its transcript). If you already started typing something new, your draft is kept.
- The Assistant knows you stopped it: later messages of the day tell the AI "(stopped by the user)" and what was kept
  or rolled back.
- REST API: `POST /api/captures/{id}/stop`, `/rollback` and `/keep`, listed in the OpenAPI document. Captures have a
  new `Stopped` state and a `stopResolution` field.

### Changed

- While a reply runs, the message box stays editable so you can draft the next message; sending waits until the reply
  ends or you stop it.
- Errors and timeouts still undo everything automatically, as before; only a stop you asked for keeps changes until
  you choose.

### Fixed

- **Small local models keep calling functions after a few messages.** Since v1.10.0 the Assistant sent the day's
  earlier messages back with their actions written as text ("set_status: … todo → doing"). By the third or fourth
  message, small local models such as qwen3:8b copied that text into their reply instead of calling a function, so
  nothing changed and no action card appeared. Earlier actions now go back as real function calls with their results,
  the same shape the AI's own tool loop uses, for every provider (Claude, OpenAI, Azure AI Foundry, Local). A Plan
  request still gets the plain-text summary, since it offers no functions to call. The system prompt also says that
  describing a change does not apply it. Lines a model already wrote as fake actions on earlier messages of the day are
  left out when those answers are sent back, so a day affected by the bug recovers too.

## [1.10.0] - 2026-12-08

The Daily Tracker's "AI activity" rail is now the **Assistant**: a chat panel with the message box at the bottom, and
the AI remembers what you said earlier today.

### Added

- **The Assistant remembers today's conversation.** Each message is sent with the earlier messages of the same day,
  so after "add a task to review Ana's PR" you can say "make the review P1" and that task changes; no new one is
  created. "Remembers today" in the panel's head says so. Tomorrow starts a fresh conversation; yesterday's stays in
  History.
- **Narrow windows (860 px and below):** the Assistant opens as a drawer from the right, with the floating
  **Assistant** button (it shows a dot while a reply is running), `Ctrl+J` (`⌘J` on a Mac) or `/`. `Esc` or × closes
  it.
- **Show / hide Assistant** in the command palette (`Ctrl+J` / `⌘J`). In a wide window it puts the cursor in the
  message box.

### Changed

- **The message box moved into the Assistant panel**, under the conversation, as in any chat. The tabs and the
  selected view now use the full height of the page. The newest message is at the bottom, and the panel follows it
  while you are at the bottom.
- The panel is 380 px wide (340 px at 1100 px and below). Messages start with a day divider; your messages show the
  source and time above them.
- **Composer:** a round microphone button (hold to talk, `Alt+M`), "Shift+Enter new line", and **Send** (`Ctrl+Enter`,
  `Enter` still sends). Voice recording, transcribing and the transcript review all happen in the panel; Discard and
  Re-record are icon buttons.
- **Without an AI provider** the panel says "The Assistant needs an AI provider" with **Add a key**; what you type
  still becomes a plain task with **Add task**.
- "Add manually" left the message box: use the quick-add row in Today, or press `N`.
- Palette and shortcut names: "Focus Assistant message box" (`/`), "Send message to Assistant", and the help group
  "Daily Tracker — Assistant".

## [1.9.1] - 2026-12-06

### Changed

- **Mermaid diagrams are light by default.** New diagrams use Mermaid's standard **Default** theme on a white
  background, also while DevTools is dark, so what you see is what you share with other teams. Diagrams you already
  saved keep their theme; pick **Default** in the theme select to switch one. **Match app** is still available.
- **Diagrams look the way other Mermaid tools draw them:** Mermaid's own font, flowchart arrows that run straight with
  rounded corners, and edge labels ("Yes", "No") on a solid grey box sitting on the line.

### Fixed

- **Zooming into a Mermaid diagram no longer blurs it.** The preview was always SVG, but a CSS hint made the browser
  scale a snapshot of it; now it is redrawn at every zoom level and stays sharp.

## [1.9.0] - 2026-12-06

A new tool: the **Mermaid Editor** (Diagrams group in the sidebar, or `Ctrl+K` → "Mermaid Editor"). Write Mermaid
diagrams with a live preview, see exactly where an error is, and export them as SVG, PNG or PDF. Everything works
offline: Mermaid is part of the app, not loaded from the internet.

### Added

- **Live preview beside the source.** The diagram redraws 250 ms after you stop typing. Drag the divider (or focus it
  and press `←` / `→`) to give the source 20–75 % of the width; the split is kept. The source editor highlights Mermaid
  keywords, node ids, labels and comments, and has the same editor keys as the other tools.
- **Errors on the line, and the last good diagram stays.** A mistake underlines the line in the editor and explains it
  ("Parse error on line 7: expected “}” to close node `F{Payment OK?`"), with **Go to line**. The preview keeps the
  last diagram that worked, dimmed, under "Showing previous preview", so the picture never vanishes while you type.
- **Pan and zoom.** Drag to pan, `Ctrl+wheel` (⌘ on a Mac) zooms at the cursor, `=` / `-` zoom, `Shift+0` is 100 %
  and `Ctrl+0` fits the diagram. With the preview focused, the arrow keys pan.
- **Themes.** "Match app" follows the DevTools light or dark theme (and changes with it); Default, Forest, Neutral and
  Dark are mermaid's own. The theme is saved with each diagram.
- **Export and copy.** `Ctrl+E` opens the export dialog with a preview: SVG, PNG (1x or 2x) or PDF, a transparent
  background or not, the theme as previewed or forced light or dark, and the file name (`checkout-flow@2x.png`).
  Copy the image, the SVG markup or the source from the same dialog, or `Ctrl+Shift+C` to copy the image directly.
  Very large diagrams are scaled down to fit the browser's canvas limit, and the message says so. PDF pages are the
  size of the diagram, with the diagram as a sharp 2x image.
- **Saved diagrams.** `Ctrl+S` saves; the first time it asks for a name (names are unique, ignoring case). The
  drawer (`Alt+D`) lists saved diagrams newest first with their type and when they were edited, filters by name, and
  deletes with Undo. Unsaved edits are kept as a working copy, so switching diagrams or closing the app loses nothing.
- **Start quickly.** Templates for flowchart, sequence, class, ER, state and Gantt diagrams, and snippets (decision,
  subgraph, class style) from **Templates** (`Alt+T`). Open a `.mmd`, `.mermaid` or Markdown file (`Ctrl+O`) or drop
  one on the page — a Markdown file with several ```` ```mermaid ```` blocks asks which one to open. **Paste**
  (`Ctrl+Shift+V`) opens the clipboard as a new diagram.
- Narrow windows show Source and Preview as tabs (`Ctrl+Shift+P` switches). Every action is also in the command
  palette, including one-step exports (SVG, PNG 1x/2x, PDF). In a normal browser tab, `Ctrl+O`, `Ctrl+E`,
  `Ctrl+Shift+C` and `Ctrl+Shift+P` may be taken by the browser; they work in the desktop window.

## [1.8.0] - 2026-12-06

A new tool: the **Diff Viewer** (Text group in the sidebar, or `Ctrl+K` → "Diff Viewer"). Compare two texts or files
side by side in two real code editors, move between changes with GoLand keys, and compare JSON by value.

### Added

- **Two full editors.** Both sides have syntax highlighting (from the file name or the content) and the GoLand
  editor keys (duplicate, delete and move line, comment, fold, go to line, find). The diff updates 300 ms after you
  stop typing. Load a side with **Open file**, **Paste**, by typing, or by dropping a file on that half of the page —
  drop two files at once to fill both sides.
- **A diff that lines up.** Lines added inside a changed block never push the rows after them out of line. Added
  lines are green, removed red, modified blue, with the changed words highlighted; filler rows are hatched. The stats
  read `+4 −1 ~4`, and a modified line counts once.
- **Move between changes:** "Change 2 of 3" with `F7` / `Shift+F7` (wrapping at the ends) or the toolbar arrows. The
  current change is marked on both sides.
- **Apply a change to the other side** with the » / « buttons next to each change or `Ctrl+Shift+→` / `Ctrl+Shift+←`.
  It is one edit in that editor, so `Ctrl+Z` there undoes it.
- **Ignore whitespace, case and line endings** (line endings are ignored by default). Unchanged stretches longer than 6
  lines collapse to "N hidden lines" (click to expand); **Collapse unchanged** turns this off.
- **JSON-aware mode** (`Ctrl+Shift+J`): both sides are shown normalised (keys sorted, 2-space indent) and a
  **Semantic changes** panel lists what changed by path, e.g. `~ $.Logging.LogLevel.Default "Information" →
  "Warning"`. Click a row to jump to it in both editors. Ignore key order and Ignore array order are options. If a
  side is not valid JSON, the page says where ("Right side isn’t valid JSON — line 9, column 52"), marks the line, and
  shows a plain text diff until it parses.
- **Copy as patch** (`Ctrl+Shift+C`): a unified diff with 3 lines of context and `--- a/<left>` / `+++ b/<right>`
  headers that `git apply` accepts.
- Side by side or inline view; narrow windows switch to inline on their own. **Swap sides** and **Clear** (with Undo).
  A **GoLand keymap** panel lists the diff and editor keys for your platform, with a link to all shortcuts (`F1`).
- Both sides (up to 10 MB each), their file names and the options are kept for next time. Above 5 MB per side,
  unchanged regions stay collapsed so the view stays responsive.
- Keyboard: `F7` / `Shift+F7` next / previous change, `Ctrl+Shift+→` / `Ctrl+Shift+←` apply, `Ctrl+Shift+J` JSON-aware
  mode, `Ctrl+Shift+I` ignore whitespace, `Ctrl+Shift+C` copy as patch, `Ctrl+O` / `Ctrl+Shift+O` open a file on the
  left / right, `Ctrl+Tab` switch between sides (⌘ instead of Ctrl on a Mac; ⌃⇥ to switch sides). In a normal browser
  tab, `Ctrl+O`, `Ctrl+Shift+C`, `Ctrl+Shift+I`, `Ctrl+Shift+J` and `Ctrl+Tab` may be taken by the browser; they work
  in the desktop window, and every action is also in the command palette.

## [1.7.0] - 2026-12-06

A new tool: the **JSON Viewer** (JSON group in the sidebar, or `Ctrl+K` → "JSON Viewer"). It shows any JSON as a tree
with the real key names, so you can explore a large API response without scrolling through raw text.

### Added

- **A tree that stays fast on big files.** Open a file (up to 50 MB), drop one anywhere on the page, paste, or read the
  clipboard. Objects and arrays fold and unfold; the first three levels open by default (arrays with more than 100
  items stay closed). Only the rows on screen are drawn, so a file with hundreds of thousands of nodes still scrolls
  smoothly. Each row shows its type and size, and long values are cut at 200 characters.
- **Search keys, values or both.** Matches are highlighted, the count shows "2 of 249", and `F3` / `Shift+F3` (or
  `Enter` / `Shift+Enter` in the search box) move to the next or previous match and open the branches above it.
- **An inspector for the selected node:** its path, its value pretty-printed, its type and size ("string · 24 chars ·
  contains \n"), and how a number is stored ("89.0" kept as written). **Copy value** and **Copy path**, with the path
  as JSONPath (`$.orders[0].customer.email`), JavaScript (`data.orders[0].customer.email`) or jq
  (`.orders[0].customer.email`).
- **Raw view**, editable, with the same text as the tree: edit it and the tree is rebuilt as you type. Switching views
  keeps your place — the selected node is shown in the editor, and the node at the cursor is selected in the tree.
- **Clear errors.** Invalid JSON shows where it breaks ("Can’t build the tree: unexpected end of input — line 4,812,
  column 1"); a file cut off mid-download lists the brackets still open. **Go to** jumps to the error in Raw view,
  and **Open in Validator** takes the text to the JSON Validator.
- The document (up to 10 MB), the view, the search, the path format and which branches are open are kept for next
  time. **Clear** has Undo. A sample (an orders API response) shows what the tool does.
- Keyboard: arrow keys move through the tree (`←` / `→` fold and unfold), `Ctrl+F` search, `F3` / `Shift+F3` next /
  previous match, `Ctrl+Shift+C` copy value, `Ctrl+Alt+C` copy path, `Ctrl+Shift+]` / `Ctrl+Shift+[` expand / collapse
  all, `Ctrl+Shift+R` switch between Tree and Raw, `Ctrl+O` open a file, `Ctrl+Shift+Backspace` clear (⌘ instead of
  Ctrl on a Mac). In Raw view, `Ctrl+F` and `F3` belong to the editor. All are listed under Shortcuts (`F1`) and in
  the command palette.

### Fixed

- The code editor no longer turns a pasted or loaded text's line endings into Windows line endings (CRLF) after the
  first edit, so sizes and positions stay the same as in the original file.

## [1.6.0] - 2026-12-06

A new tool: the **Regex Checker** (Text group in the sidebar, or `Ctrl+K` → "Regex Checker"). It runs your pattern
on the same .NET engine your C# code uses, so what matches here matches in your app.

### Added

- **Live matches as you type.** Every match is highlighted in the test text, and the table lists each one with its
  position (line and column) and its groups — named groups by name, others as `$1`, `$2`. The pattern is coloured
  (groups, classes, quantifiers, escapes), and clicking a row or pressing `F3` / `Shift+F3` jumps to the next or
  previous match.
- **Flags as chips:** IgnoreCase, Multiline, Singleline, ExplicitCapture, IgnorePatternWhitespace and RightToLeft,
  plus NonBacktracking for patterns that must never hang. The `RegexOptions` line under the pattern always shows
  exactly what you would write in C#.
- **Replace preview.** Type a replacement (`$1`, `${name}`, `$&` …) and see the result with every inserted part
  highlighted. Copy the result, or copy the matches as CSV.
- **Copy as C#** gives you the `new Regex(@"…", RegexOptions…, TimeSpan.FromMilliseconds(250))` line to paste into
  your code.
- **A timeout guard.** A pattern that backtracks without end (like `^(a+)+$` on a long line) stops after the timeout
  you choose (100 ms to 5 s) instead of freezing the app, says which part of the pattern is to blame, and offers
  fixes: make the group atomic, simplify the nested quantifier, switch to NonBacktracking, or raise the timeout.
- **Clear syntax errors**, with the position marked in the pattern ("Unterminated (?<name> group at position 4 — add a
  closing )").
- **Test text from anywhere:** type it, paste it, open a file or drop one on the page (up to 5 MB). A sample (a
  `git log`) shows what the tool does, and a cheat sheet of common pieces inserts them into the pattern.
- Your pattern, flags, replacement and test text are kept for next time. **Clear** has Undo.
- Keyboard: `Alt+P` focus the pattern, `F3` / `Shift+F3` next / previous match, `Alt+I` / `Alt+M` / `Alt+S` /
  `Alt+N` / `Alt+X` toggle a flag, `Alt+R` show the replace preview, `Ctrl+Shift+C` copy as C#, `Ctrl+O` open a file,
  `Ctrl+Shift+V` paste the test text (⌘ instead of Ctrl on a Mac). All are listed under Shortcuts (`F1`) and in the
  command palette.

## [1.5.0] - 2026-12-05

A new tool: the **UUID Generator** (Encode & generate group in the sidebar, or `Ctrl+K` → "UUID Generator").

### Added

- **Generate 1 to 10,000 UUIDs** at once: **v4** (random) or **v7** (time-ordered). A v7 batch is always in
  ascending order, so it sorts the way it was created — good for database keys. Changing the version or the count
  generates a new list.
- **Format it the way your code needs**, live on the list, the copies and the download: lower or UPPERCASE, with or
  without hyphens, wrapped in `{ }`, `"…"` or `Guid.Parse("…")`. **Copy all** joins the list one per line, with commas,
  with commas and quotes, or as a JSON array.
- **Copy one, the first, or all**, or **download** the list as `uuids-v7-25.txt`. In a v7 the timestamp part is
  coloured, and the version digit is in bold in every row.
- **Decode any UUID**: paste it with or without hyphens, in braces, in quotes, as `Guid.Parse("…")` or
  `urn:uuid:…`. You see its version and variant, the random parts, a coloured map of its fields and — for v1, v6 and
  v7 — the time it was made, in UTC and in your local time ("3 minutes ago"). The Nil and Max UUIDs are named.
- **Clear errors.** A value that is not a UUID says exactly why ("Character 15 “g” is not a hex digit, and the value
  has 31 hex digits — a UUID needs 32"), with the bad character underlined.
- **Validate a whole list:** drop a `.txt` (one per line) or `.csv` (up to 5 MB) to see how many are valid and the
  first 20 that are not, with their line numbers.
- Your options, the generated list and the decode input are kept for next time. **Clear** has Undo.
- Keyboard: `Ctrl+Enter` generate, `Ctrl+Shift+C` copy all, `Ctrl+Shift+1` copy first, `Ctrl+S` download,
  `Ctrl+Shift+V` decode from the clipboard (⌘ instead of Ctrl on a Mac). All are listed under Shortcuts (`F1`) and in
  the command palette. In a browser tab, `Ctrl+Shift+C` may open the browser's inspector: use the **Copy all** button
  or the palette there.

## [1.4.0] - 2026-12-05

A new tool: **Base64** (Encode & generate group in the sidebar, or `Ctrl+K` → "Base64").

### Added

- **Encode and decode as you type.** The result appears a moment after you stop typing; `Ctrl+Enter` converts at
  once. The first thing you type or paste picks the direction: Base64 is decoded, anything else is encoded.
- **Decode anything that is Base64:** the standard or the URL-safe alphabet (`-` `_`), with or without `=` padding,
  with line breaks, and with a `data:image/png;base64,` prefix (shown dimmed, with its type).
- **See what it is.** The decoded bytes are recognised from their content: a **PDF** shows its page count and a
  preview, an **image** (PNG, JPEG, GIF, WebP, SVG) shows its size, a preview and whether it has transparency, text is
  shown as text. Every result also has **Hex** and **Text** views.
- **Download with a sensible name.** The file name is taken from the file you opened (or typed by you), and the
  extension is detected from the content (`.pdf`, `.png`, `.jpg`, `.gif`, `.webp`, `.zip`, `.svg`, `.txt`, `.bin`).
  **Copy image** puts a decoded image on the clipboard.
- **Encode text or any file.** Open or drop a file of any type up to 50 MB, or type text and choose UTF-8, UTF-16 LE
  or Latin-1. Options: **base64url** (`-` `_`, no padding), **Wrap at 76**, and **As data URI**. The footer confirms
  that the output decodes back to the same bytes (Round-trip check ✓).
- **Clear errors.** A character that is not Base64 is marked in the input with its line and column; **Jump to error**
  moves the caret there and **Ignore invalid characters** decodes without them. A pasted JWT gets a hint to split it at
  the dots.
- **Use output as input** moves the result to the input and flips the direction.
- **Open, paste or drop**; a `.b64` file, or a text file that contains only Base64, is opened for decoding. A sample
  PDF is included, and **Clear** has Undo.
- Your options and input are kept for next time (input text up to 1 MB; a file you encoded is not stored).
- Keyboard: `Ctrl+Enter` convert, `Ctrl+Shift+E` switch encode / decode, `Ctrl+Shift+S` use output as input, `Ctrl+O`
  open file, `Ctrl+Shift+V` paste from clipboard, `Ctrl+Shift+C` copy output, `Ctrl+S` download (⌘ instead of Ctrl on a
  Mac). All are listed under Shortcuts (`F1`) and in the command palette.

## [1.3.0] - 2026-12-05

A new tool: the **JSON Normalizer** (JSON group in the sidebar, or `Ctrl+K` → "JSON Normalizer").

### Added

- **Rename every key to one case:** snake_case, camelCase or PascalCase. The output updates as you type, renamed keys
  are underlined, and a table lists every rename with its path, line and column. Values are never touched: numbers,
  strings and escapes come out exactly as typed.
- **Recursive** (on by default) renames keys at every level; turn it off to rename only the top-level object's keys.
- **Acronyms:** split them (`userID` → `user_id`, `userId`) or keep them (`requestID`, `IPAllowList`).
- **Collisions.** When two keys in one object would get the same name (`userId` and `user_id`), the tool says where
  and lets you choose: **keep the first** and suffix the rest (`user_id`, `user_id_2`), **keep the second**, **leave
  both keys unrenamed**, or **fail** (no output until you fix the input). The colliding lines are marked in the output, **Show in output** jumps there, and changing the rule can be
  undone.
- **Sort keys** (optional) sorts object keys alphabetically at every level, after renaming.
- **Errors** show the line and column, marked in the input. The output keeps the last valid result, labelled as such,
  until the input parses again.
- **Copy output**, **Download** (`<name>.snake.json`, `.camel.json` or `.pascal.json`) and **Copy rename map as CSV**
  (`path,before,after,collision`).
- **Output → input** moves the result into the input to keep working on it, with Undo.
- **Open, paste or drop** `.json`, `.jsonc` or `.txt` files up to 50 MB, a **sample**, and **Clear** with Undo. Your
  input and options are kept for next time (inputs up to 10 MB).
- Keyboard: `Alt+Shift+P` PascalCase, `Alt+Shift+M` camelCase, `Alt+Shift+S` snake_case, `Ctrl+Shift+C` copy output,
  `Ctrl+S` download, `Ctrl+O` open file, `Ctrl+Shift+Backspace` clear (⌘ instead of Ctrl and ⌥ instead of Alt on a
  Mac). All are listed under Shortcuts (`F1`) and in the command palette.

## [1.2.0] - 2026-12-03

A new tool: the **JSON Minifier** (JSON group in the sidebar, or `Ctrl+K` → "JSON Minifier").

### Added

- **Minify or pretty-print as you type.** The output updates a moment after you stop typing, in a read-only editor
  next to your input. Pretty-print with **2 spaces, 4 spaces or tabs**; minified output is soft-wrapped.
- **Exactly what you typed.** Only whitespace changes: numbers (`89.0`, `1874.50`), escapes (`\n`, `\"`, `\u00fc`)
  and characters such as `ü` come out byte for byte.
- **Size before and after:** `12.4 KB → 7.1 KB` with the change (`−42.7%` in green, amber when the output is
  larger), bars and line counts.
- **Sort keys** (optional) sorts object keys in the output, at every level; arrays keep their order and your input is
  not touched.
- **JSONC** (appsettings, tsconfig): when the input only fails because of comments or trailing commas, the error says
  how many were found and offers **Strip comments and minify**. Your input stays as typed; Undo brings the error back.
- **Errors** show the line and column, marked in the input editor, with the same messages as the JSON Validator.
- **Copy output** and **Download** (`<name>.min.json` or `<name>.pretty.json`). In the desktop app, Download asks
  where to save when the window supports it.
- **Open, paste or drop** `.json`, `.jsonc` or `.txt` files up to 50 MB, **Read clipboard**, a **sample**, and
  **Clear** with Undo.
- Your input and options are kept for next time (inputs up to 10 MB). Above 10 MB the output waits until you stop
  typing for a second.
- Keyboard: `Alt+Shift+M` minify, `Alt+Shift+P` pretty-print, `Ctrl+Shift+C` copy output, `Ctrl+S` download,
  `Ctrl+O` open file, `Ctrl+Shift+Backspace` clear (⌘ instead of Ctrl and ⌥ instead of Alt on a Mac). All are listed
  under Shortcuts (`F1`) and in the command palette.

## [1.1.0] - 2026-12-03

A new tool: the **JSON Validator** (JSON group in the sidebar, or `Ctrl+K` → "JSON Validator").

### Added

- **Validates as you type.** Every error shows its exact line and column, is marked in the editor (tinted line,
  message at the end of the line) and is listed in a Problems panel; click a problem to jump to it, or press `F8`.
- **Plain-language messages with a hint**, for example "Expected ',' or '}' — line 14, column 5" with "Line 13 ends
  without a comma after "EUR"." Missing commas get a one-click **Insert ","** fix (undo with `Ctrl+Z`).
- **Strict JSON (RFC 8259):** comments, trailing commas, single quotes and `NaN` are reported as errors.
- **Not JSON at all?** XML, HTML (with a hint when it looks like a proxy error page) and form data are recognised
  and named instead of a confusing parse error.
- **Optional JSON Schema** (draft-06 to 2020-12): turn on the JSON Schema switch, then type or paste a schema, or
  pick the sample or a recent one. Violations show the JSON path and are marked in amber. Remote `$ref`s are not
  fetched.
- **Stats** for valid JSON: keys, max depth, size, arrays and items, and how long parsing took.
- **Open, paste or drop** `.json`, `.jsonc` or `.txt` files up to 50 MB (binary files are refused), **Read
  clipboard**, and a **sample** to try it out.
- **Format** (keeps your indent and line endings), **Copy problems**, and **Clear** with Undo.
- Your input, schema and switch are kept for next time (inputs up to 10 MB).
- **Large inputs** stay responsive: above 10 MB the validator waits for **Validate** (`Ctrl+Enter`) instead of
  checking on every keystroke.
- Select all and type or paste over it to start fresh: the file name goes back to `untitled.json`.
- Keyboard: `Ctrl+Enter` validate, `F8` next problem, `Ctrl+Shift+F` format, `Ctrl+Shift+J` schema switch,
  `Ctrl+Shift+C` copy problems, `Ctrl+O` open file, `Ctrl+Shift+Backspace` clear (⌘ instead of Ctrl on a Mac).
  All are listed under Shortcuts (`F1`). In a normal browser tab the browser may take `Ctrl+Shift+J` and
  `Ctrl+Shift+C` for its own developer tools; the desktop app and the command palette always work.

## [1.0.5] - 2026-12-03

### Fixed

- The command palette's search field no longer draws a tight focus ring around the text, and the palette has more
  room around its search field, list and footer.
- The page title no longer shows a focus ring when the app opens or you switch tools.

## [1.0.4] - 2026-12-03

Run the Daily Tracker's AI on your own computer — free, offline, and nothing leaves your machine.

### Added

- **Local model** provider (Settings → AI providers) for **Ollama**, **LM Studio** and any other server that speaks
  the OpenAI API (llama.cpp, vLLM…).
  - **Ollama** and **LM Studio** buttons fill in the server address; **Refresh models** lists the models the
    server has and picks one for you.
  - No API key needed (an optional field is there for servers that ask for one).
  - Pick a model that supports tool calling, such as `qwen3` or `llama3.1`. Test connection tells you if the model
    did not call the tool.
  - The first request can take a while as the model loads, so local models get 3 minutes instead of 60 seconds.
  - Clear errors when the server is not running or the model is not pulled yet.
  - Running DevTools in Docker? Use `http://host.docker.internal:11434/v1` as the address.
  - **Let the model think before answering** (on by default). Thinking models such as `qwen3` are more accurate
    when one capture mentions several things; turn it off for answers about 5× faster.
  - `localhost` addresses are sent as `127.0.0.1`, which saves about 2 seconds per connection on Windows.
  - If the provider marked Default has no key but another one is set up (for example only a local model), the
    tracker uses the one that is set up, and Settings shows it as Default.
- **OpenAI: Let the model think before answering** (on by default), the same switch as on the Local model card.
  - On: DevTools uses OpenAI's Responses API (`/v1/responses`), where reasoning models such as GPT-5 can think and
    call tools in the same request. This fixes captures that failed on reasoning models.
  - Off: the faster Chat Completions API (`/v1/chat/completions`) without reasoning, as before.
  - Using a restricted API key? Give it **Request** access to `/v1/responses`, and also to `/v1/chat/completions`
    if you turn the switch off.

### Fixed

- **Settings → AI providers:** the eye button next to an API key now shows and hides the key you are typing.
  Before, it saved the key and emptied the field. The browser's own second eye inside the field is gone.
- **Settings → AI providers:** the Model ID suggestions open in a list that matches the app's theme, instead of the
  browser's plain popup. Type to filter, use ↑/↓ and Enter, or type any other model ID.
- **Settings → AI providers:** the Model ID list only shows models you can use. Claude and OpenAI list the models
  your key can reach (read when you open the card or save a key, and with **Refresh models**); the local server
  lists what it has. Azure AI Foundry can't list deployments with a key, so you type the deployment name.
- **Every drop-down** (item kind and priority, History range, microphone, voice language, editor font size) now opens
  a list in the app's own style instead of the browser's. Keyboard works as before: Space or ↓ opens, ↑/↓ and Enter
  pick, Esc closes, and typing a letter jumps to the next option starting with it.
- **Daily Tracker:** the AI activity panel scrolls to each new message and follows the answer while it streams
  (unless you have scrolled up to read). The last message no longer touches the bottom edge.

## [1.0.3] - 2026-12-03

### Fixed

- **macOS:** the signed app promised in 1.0.2 is now available. The 1.0.2 macOS build stopped while signing, so it
  shipped no macOS download or update. This release contains the 1.0.2 fix: no more "DevTools is damaged and
  can't be opened"; the first launch still asks you to choose **Open Anyway** in
  System Settings → Privacy & Security.

## [1.0.2] - 2026-12-03

### Fixed

- **macOS:** the downloaded app no longer shows "DevTools is damaged and can't be opened". It is now signed
  (ad-hoc, not notarized), so the first launch still asks you to choose **Open Anyway** in
  System Settings → Privacy & Security.

## [1.0.1] - 2026-12-03

DevTools gets its own icon, so it is easy to find in the Dock, the Start menu and your browser tabs.

### Added

- **App icon.** DevTools now has its own icon in the Dock, Finder and Launchpad on macOS, on the taskbar, Start menu
  and installer on Windows, and as the browser tab icon. The sidebar shows the logo too.

## [1.0.0] - 2026-12-03

The first tool: the **Daily Tracker**. Say or type what you're working on, and it becomes tasks and tickets.

### Added

- **Daily Tracker** (sidebar → Productivity, or `Alt+1`).
  - **Capture bar:** type something like "started PAY-1423, OPS-88 blocked until infra rotates creds, call Ana at
    2pm" and press Enter.
    - With an AI provider, every change the AI makes shows up as a card in the AI activity panel, and each card
      has its own **Undo**.
    - The AI never deletes anything on its own: it asks, and you choose **Delete** or **Keep**.
  - **Voice:** hold the mic button or `Alt+M`, speak, release.
    - Speech is transcribed on your computer with Whisper. Audio never leaves the machine.
    - The transcript can be edited before you send it. Words Whisper was unsure of are underlined.
    - The first time you use voice, the `base` model (142 MB) downloads.
  - **Works without AI.** With no key, what you type becomes a plain task. **Add manually** and inline editing
    (`E`) always work.
  - **Ticket keys** such as `PAY-1423` become linked tickets. Set the link for each prefix in
    Settings → Ticket links.
  - **Views:**
    - **Today:** group by status or by priority. Reorder by dragging or with `Alt+Shift+↑/↓`.
    - **Pending:** unfinished items from earlier days, with how many days old each one is, plus
      **Move all to today** and **Drop** (Drop can be undone).
    - **History:** past days, with search.
    - **Stand-up:** a summary built from your tracker. You can edit it, then copy it as Markdown or for Slack.
  - **Plan my day:** the AI suggests an order of work. It doesn't change anything.
  - **Keyboard:** every action has a shortcut. Press `F1` to see them all.
- **Settings → AI providers:**
  - Claude, OpenAI and Azure AI Foundry, each with a model ID and an API key. Keys are stored encrypted on this
    device.
  - **Test connection** makes one tiny request to check the key and the model.
- **Settings → Voice:**
  - Download, switch and delete Whisper models (tiny, base, small, medium). Downloads show progress and can be
    cancelled.
  - A microphone picker with a level meter, and a choice of language: auto, English or Spanish.
- **REST API** for scripts:
  - `/api/items` and `/api/captures`.
  - The OpenAPI description is at `/openapi/v1.json`.

### Changed

- Page shortcuts no longer take over text-editing keys in text fields: `Ctrl+Z`, `Ctrl+V`, arrows with modifiers.
- **macOS:** the app now tells macOS why it needs the microphone, so voice capture can ask for permission.

### Upgrading

Your database is backed up and upgraded automatically on first start. Nothing else to do.

## [0.1.2] - 2026-12-02

- fix: capture release ID when creating draft

## [0.1.1] - 2026-12-02

The foundation: an app with no tools yet, but everything the tools will plug into.

### Added

- **Desktop app for Windows and macOS.** It installs without admin rights, opens in its own window, and updates
  itself from GitHub Releases: it checks quietly at launch, downloads in the background, and a banner offers
  **Restart to update**.
- **Web app and Docker image.** The same app in a browser tab (`ghcr.io/xyxdotdev/toolbox`). Both show a banner
  when a newer release is out.
- **App shell.** A sidebar that collapses to an icon rail (`Ctrl+B` / `⌘B`) and becomes a drawer on narrow
  windows, plus a command palette (`Ctrl+K` / `⌘K`) with an Actions group and a Tools group. Press `F1` or `?` to
  see every shortcut. `Alt+1` … `Alt+0` jump to a tool, and toasts offer Undo.
- **Shortcut labels for your platform.** They show Ctrl on Windows and Linux and ⌘ on macOS. Every shortcut the
  app lists is one that works.
- **Themes.** Dark, Light, or System (follows the OS). Toggle with `Ctrl+Shift+L` / `⌘⇧L`; the choice is remembered.
- **Settings.**
  - Appearance: theme and editor font size.
  - Updates: version, check now, check at launch, and a GitHub token while the repository is private.
  - Data: where the database lives, a backup button, and its size.
- **Local data.** One SQLite file in your user data folder:
  - Windows: `%LOCALAPPDATA%\DevTools`
  - macOS: `~/Library/Application Support/DevTools`
  - Docker: `/data`

  A backup is taken before every database upgrade, and the newest five are kept.
- **Protection from other web pages.** The app refuses requests and connections started by other sites, and the
  desktop app only answers its own window (a new secret at every launch), so a page you visit cannot use it.
- **Code editor** for the tools to come: Monaco, bundled so it works offline, with the GoLand keymap. Undo works
  after moving or deleting lines, and the editor follows the app theme and font size.
