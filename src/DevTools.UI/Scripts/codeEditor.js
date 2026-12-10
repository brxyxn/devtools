// Browser half of CodeEditor.razor and DiffEditor.razor. EditorInterop.cs loads this ES module with
//   await JS.InvokeAsync<IJSObjectReference>("import", "./_content/devtools-ui/dist/codeEditor.js")
// and calls the exported functions. The C# components own the state; this file only drives Monaco and reports
// edits back through a DotNetObjectReference.
//
// Text going back to .NET: Blazor Server receives JS → .NET calls over SignalR, whose messages are capped at
// 32 KB by default. Short values travel inline in the change callback; longer ones are announced with `null`
// and .NET pulls them as a byte stream (getValueBytes), which Blazor sends in chunks.

// `monaco-editor/editor/editor.main` = the editor with all its features (find, folding, multi-cursor,
// diff editor, ...) and every built-in language. Monaco 0.58 no longer offers a stable way to pick
// features one by one, and the app loads this from local disk, so bundle size is not worth fighting.
// Language workers are only started for languages we actually open.
import * as monaco from 'monaco-editor/editor/editor.main';
import { applyKeymap } from './keymap.js';
import { registerDotnetRegex } from './regexLanguage.js';
import { registerMermaid } from './mermaidLanguage.js';
// Monaco internals for the Diff Viewer's own diff (see "diff editor" below). The package's exports map lets us import
// any file under esm/vs; Vite bundles each file once, so these are the same classes editor.main uses.
import { WorkerBasedDiffProviderFactoryService } from 'monaco-editor/editor/browser/widget/diffEditor/diffProviderFactoryService';
import { DetailedLineRangeMapping, RangeMapping } from 'monaco-editor/editor/common/diff/rangeMapping';
import { LineRange } from 'monaco-editor/editor/common/core/ranges/lineRange';

// Web workers (syntax validation, folding ranges, diff computation run off the UI thread). Monaco 0.58 tries to
// create them itself with `new URL('…?esm', import.meta.url)`, but Vite only bundles the language workers that
// way, not the core editor worker: the browser then fails with "Failed to load worker script for label:
// editorWorkerService". So we hand Monaco every worker ourselves. A `?worker` import is Vite's way to bundle a
// file as a separate worker script and get back a constructor for it.
import EditorWorker from 'monaco-editor/editor/editor.worker?worker';
import JsonWorker from 'monaco-editor/language/json/json.worker?worker';
import CssWorker from 'monaco-editor/language/css/css.worker?worker';
import HtmlWorker from 'monaco-editor/language/html/html.worker?worker';
import TsWorker from 'monaco-editor/language/typescript/ts.worker?worker';

self.MonacoEnvironment = {
  getWorker(_moduleId, label) {
    switch (label) {
      case 'json': return new JsonWorker();
      case 'css': case 'scss': case 'less': return new CssWorker();
      case 'html': case 'handlebars': case 'razor': return new HtmlWorker();
      case 'typescript': case 'javascript': return new TsWorker();
      default: return new EditorWorker();
    }
  },
};

/** Values up to this many characters go back to .NET inline (UTF-8 worst case 3 bytes/char stays under 32 KB). */
const INLINE_LIMIT = 8000;
const DEFAULT_DEBOUNCE_MS = 300;
const THEMES = { dark: 'devtools-dark', light: 'devtools-light' };

const editors = new Map(); // id -> Entry: one Monaco code editor (a diff editor has two)
const diffs = new Map(); // id -> diff state (see createDiff)
let nextId = 1;
let started = false;

// ---------- one-time setup ----------

// Vite writes the Monaco styles to dist/codeEditor.css. A JS entry cannot inject its own CSS, so we add
// the <link> once, resolved relative to this module's URL.
function ensureStyles() {
  const href = new URL(/* @vite-ignore */ './codeEditor.css', import.meta.url).href;
  if (!document.querySelector(`link[href="${href}"]`)) {
    const link = document.createElement('link');
    link.rel = 'stylesheet';
    link.href = href;
    document.head.appendChild(link);
  }
}

function start(platform) {
  if (started) return;
  started = true;
  ensureStyles();
  defineThemes();
  applyKeymap(monaco, platform);
  registerDotnetRegex(monaco);
  registerMermaid(monaco);
  monaco.editor.setTheme(currentTheme());

  // JSON errors come from the app's own parser (DevTools.Core/Json, exact wording and positions, set as
  // markers). Monaco's built-in JSON diagnostics would add a second, differently worded error on the same spot,
  // and try to download any "$schema" URL. Off for every JSON editor; highlighting and folding stay.
  (monaco.json ?? monaco.languages.json)?.jsonDefaults?.setDiagnosticsOptions({ validate: false, enableSchemaRequest: false });

  // Follow the app theme: the shell sets <html data-theme> (toggle, Settings, palette, or the OS for "System").
  // Watching the attribute keeps editors in step without the C# side having to tell every editor.
  new MutationObserver(() => monaco.editor.setTheme(currentTheme()))
    .observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
}

function currentTheme() {
  return document.documentElement.dataset.theme === 'light' ? THEMES.light : THEMES.dark;
}

// Monaco themes are JS objects with hex colours, so read the design tokens (tokens.css) for both themes from
// two hidden probe elements: custom properties under [data-theme="light"] apply to any element with that
// attribute, not only <html>. The editor then matches the rest of the app without a second colour list.
function defineThemes() {
  for (const [name, monacoName] of Object.entries(THEMES)) {
    const t = readTokens(name);
    monaco.editor.defineTheme(monacoName, {
      base: name === 'light' ? 'vs' : 'vs-dark',
      inherit: true,
      rules: [
        { token: 'comment', foreground: bare(t['--syn-comment']), fontStyle: 'italic' },
        { token: 'string', foreground: bare(t['--syn-string']) },
        { token: 'string.key.json', foreground: bare(t['--syn-key']) },
        { token: 'string.value.json', foreground: bare(t['--syn-string']) },
        { token: 'number', foreground: bare(t['--syn-number']) },
        { token: 'keyword', foreground: bare(t['--syn-keyword']) },
        { token: 'delimiter', foreground: bare(t['--syn-punct']) },
        // .NET regex (regexLanguage.js): escapes such as \d and \b in the key colour, as the Regex Checker mockup.
        { token: 'escape.regex', foreground: bare(t['--syn-key']) },
        // Mermaid (mermaidLanguage.js): node ids in the key colour, as the Mermaid Editor mockup.
        { token: 'variable.mermaid', foreground: bare(t['--syn-key']) },
      ],
      colors: {
        'editor.background': t['--bg-inset'],
        'editor.foreground': t['--fg'],
        'editorLineNumber.foreground': t['--fg-subtle'],
        'editorLineNumber.activeForeground': t['--fg'],
        'editor.lineHighlightBackground': t['--bg-hover'],
        'editor.lineHighlightBorder': '#00000000',
        'editorCursor.foreground': t['--accent'],
        'editor.selectionBackground': t['--match-alt-bg'],
        'editor.inactiveSelectionBackground': t['--accent-soft'],
        'editor.findMatchBackground': t['--match-bg'],
        'editor.findMatchHighlightBackground': t['--match-bg'],
        'editorBracketMatch.border': t['--accent-border'],
        'editorBracketMatch.background': '#00000000',
        'editorWidget.background': t['--bg-raised'],
        'editorWidget.border': t['--border-strong'],
        'editorGutter.background': t['--bg-inset'],
        'input.background': t['--bg-inset'],
        'input.border': t['--border'],
        'focusBorder': t['--accent'],
        'editorError.foreground': t['--err'],
        'editorWarning.foreground': t['--warn'],
        'editorInfo.foreground': t['--info'],
        'diffEditor.insertedTextBackground': t['--diff-add-word'],
        'diffEditor.removedTextBackground': t['--diff-del-word'],
        'diffEditor.insertedLineBackground': t['--diff-add-bg'],
        'diffEditor.removedLineBackground': t['--diff-del-bg'],
        // The hatching of filler rows (lines that exist only on the other side).
        'diffEditor.diagonalFill': name === 'light' ? '#00000014' : '#ffffff12',
      },
    });
  }
}

const TOKEN_NAMES = [
  '--bg-inset', '--bg-hover', '--bg-raised', '--fg', '--fg-subtle', '--border', '--border-strong',
  '--accent', '--accent-soft', '--accent-border', '--match-bg', '--match-alt-bg', '--err', '--warn', '--info',
  '--diff-add-bg', '--diff-add-word', '--diff-del-bg', '--diff-del-word',
  '--syn-comment', '--syn-string', '--syn-key', '--syn-number', '--syn-keyword', '--syn-punct',
];

function readTokens(theme) {
  const probe = document.createElement('div');
  probe.dataset.theme = theme;
  probe.hidden = true;
  document.body.appendChild(probe);
  const style = getComputedStyle(probe);
  const tokens = {};
  for (const name of TOKEN_NAMES) tokens[name] = toHex(style.getPropertyValue(name).trim());
  probe.remove();
  return tokens;
}

// Any CSS colour → "#rrggbb" or "#rrggbbaa". A canvas normalises the syntax for us: it reports opaque colours
// as "#rrggbb" and translucent ones as "rgba(r, g, b, a)".
let colorContext = null;
function toHex(color) {
  colorContext ??= document.createElement('canvas').getContext('2d');
  colorContext.fillStyle = '#000000';
  colorContext.fillStyle = color || '#000000';
  const value = colorContext.fillStyle;
  if (value.startsWith('#')) return value;
  const [r, g, b, a = 1] = value.match(/[\d.]+/g).map(Number);
  const hex = (n) => Math.round(n).toString(16).padStart(2, '0');
  return `#${hex(r)}${hex(g)}${hex(b)}${hex(a * 255)}`;
}

/** Token rules want colours without "#" (and without alpha). */
const bare = (hex) => hex.slice(1, 7);

function baseOptions(options) {
  return {
    fontSize: options.fontSize ?? 13,
    fontFamily: getComputedStyle(document.documentElement).getPropertyValue('--font-mono').trim() || undefined,
    readOnly: options.readOnly ?? false,
    wordWrap: options.wordWrap ? 'on' : 'off',
    automaticLayout: true,
    minimap: { enabled: false },
    scrollBeyondLastLine: false,
    fixedOverflowWidgets: true,
    ariaLabel: options.ariaLabel ?? 'Code editor',
    placeholder: options.placeholder ?? undefined,
  };
}

// A one-line input that is still Monaco (the Regex Checker's pattern): no gutter, no scrollbars, no suggestions.
// Enter is swallowed and pasted line breaks are removed (see keepSingleLine).
function singleLineOptions() {
  return {
    lineNumbers: 'off',
    glyphMargin: false,
    folding: false,
    lineDecorationsWidth: 0,
    lineNumbersMinChars: 0,
    renderLineHighlight: 'none',
    overviewRulerLanes: 0,
    overviewRulerBorder: false,
    hideCursorInOverviewRuler: true,
    scrollBeyondLastColumn: 0,
    scrollbar: { vertical: 'hidden', horizontal: 'hidden', alwaysConsumeMouseWheel: false, useShadows: false },
    wordWrap: 'off',
    quickSuggestions: false,
    suggestOnTriggerCharacters: false,
    wordBasedSuggestions: 'off',
    parameterHints: { enabled: false },
    links: false,
    contextmenu: false,
    padding: { top: 0, bottom: 0 },
    find: { addExtraSpaceOnTop: false, seedSearchStringFromSelection: 'never' },
  };
}

function keepSingleLine(entry) {
  const editor = entry.editor;
  entry.subscriptions.push(
    editor.onKeyDown((e) => {
      if (e.keyCode === monaco.KeyCode.Enter) {
        e.preventDefault();
        e.stopPropagation();
      }
    }),
    // A paste (or drop) with line breaks: join the lines. The fix is its own edit, reported like typing.
    editor.onDidChangeModelContent(() => {
      const model = editor.getModel();
      if (!model || model.getLineCount() === 1) return;
      const flat = model.getValue().replace(/\r?\n|\r/g, '');
      queueMicrotask(() => {
        if (model.isDisposed() || model.getLineCount() === 1) return;
        editor.executeEdits('devtools', [{ range: model.getFullModelRange(), text: flat }]);
        editor.setPosition({ lineNumber: 1, column: flat.length + 1 });
      });
    }),
  );
}

// ---------- change reporting ----------

// An Entry tracks one Monaco code editor: its .NET callback target, the debounce timer, and whether the change
// in progress came from .NET (setValue) and so must not be echoed back.
function track(editor, dotnet, debounceMs) {
  const id = nextId++;
  const entry = {
    id, editor, dotnet, debounceMs, timer: 0, pending: false, applying: false, subscriptions: [],
    reportReplace: false, oldText: null, length: editor.getModel()?.getValueLength() ?? 0,
  };
  entry.subscriptions.push(
    editor.onDidChangeModelContent((e) => {
      const before = entry.length;
      entry.length = editor.getModel()?.getValueLength() ?? 0;
      if (entry.applying) return;
      if (entry.reportReplace && replacesAll(e, before, entry)) {
        entry.dotnet.invokeMethodAsync('OnEditorReplaced', entry.id).catch(() => {});
      }
      entry.pending = true;
      clearTimeout(entry.timer);
      entry.timer = setTimeout(() => flush(entry), entry.debounceMs);
    }),
    // Leaving the editor sends the latest text at once, so a click on a toolbar button sees it.
    editor.onDidBlurEditorText(() => flush(entry)),
  );
  editors.set(id, entry);
  return entry;
}

// One edit over the whole previous text (select all, then type, paste or delete). Undo/redo are left out, so
// undoing a replace does not count as a second one.
// Typing a bracket or quote over a selection makes Monaco wrap it instead (autoSurround): Ctrl+A then `{` gives
// `{old}` with `old` still selected, and `"` next wraps it again (`{"old"}`); the old text only goes with the first
// ordinary keystroke. `entry.oldText` remembers where the old text sits between those wraps.
function replacesAll(e, before, entry) {
  const old = entry.oldText ?? { start: 0, length: before };
  entry.oldText = null;
  if (e.isUndoing || e.isRedoing || old.length === 0) return false;
  const changes = e.changes;
  const wraps = changes.length === 2 && changes.every((c) => c.rangeLength === 0 && c.text.length === 1)
    && changes.some((c) => c.rangeOffset === old.start) && changes.some((c) => c.rangeOffset === old.start + old.length);
  if (wraps) {
    entry.oldText = { start: old.start + 1, length: old.length };
    return false;
  }
  return changes.length === 1 && changes[0].rangeOffset === old.start && changes[0].rangeLength === old.length;
}

function flush(entry) {
  clearTimeout(entry.timer);
  if (!entry.pending) return;
  entry.pending = false;
  const value = entry.editor.getValue();
  const inline = value.length <= INLINE_LIMIT ? value : null;
  entry.dotnet.invokeMethodAsync('OnEditorChanged', entry.id, inline, value.length).catch(() => {
    // The component (or the whole connection) is gone; nothing to report to.
  });
}

function untrack(id) {
  const entry = editors.get(id);
  if (!entry) return;
  clearTimeout(entry.timer);
  entry.subscriptions.forEach((s) => s.dispose());
  editors.delete(id);
}

// ---------- code editor ----------

/** Creates an editor inside `element` and returns its id (a number the C# side keeps). */
export function create(element, dotnet, options = {}) {
  start(options.platform);
  const editor = monaco.editor.create(element, {
    ...baseOptions(options),
    ...(options.singleLine ? singleLineOptions() : {}),
    value: options.value ?? '',
    language: options.language ?? 'plaintext',
  });
  const entry = track(editor, dotnet, options.debounceMs ?? DEFAULT_DEBOUNCE_MS);
  if (options.singleLine) keepSingleLine(entry);
  if (options.reportCursor) reportCursor(entry);
  entry.reportReplace = !!options.reportReplace;
  return entry.id;
}

// Sends the caret position to .NET at most every CURSOR_THROTTLE_MS (a "Ln 14, Col 5" status needs no more).
const CURSOR_THROTTLE_MS = 100;
function reportCursor(entry) {
  let timer = 0;
  const send = () => {
    timer = 0;
    const p = entry.editor.getPosition();
    if (p) entry.dotnet.invokeMethodAsync('OnCursorChanged', entry.id, p.lineNumber, p.column).catch(() => {});
  };
  entry.subscriptions.push(entry.editor.onDidChangeCursorPosition(() => {
    if (!timer) timer = setTimeout(send, CURSOR_THROTTLE_MS);
  }));
  send();
}

/**
 * Replaces the text with `value` from .NET. Goes through an edit operation (not model.setValue), so the user
 * can undo it with Ctrl+Z, and it works on read-only editors too. Not echoed back as a change.
 */
export function setValue(id, value) {
  const entry = editors.get(id);
  const model = entry?.editor.getModel();
  if (!model || model.getValue() === value) return;
  entry.applying = true;
  try {
    model.pushStackElement();
    // Keep the text's own line endings. A model created empty uses the OS default (CRLF on Windows), and an edit
    // converts inserted text to the model's EOL, so an LF document would come back as CRLF after the next keystroke.
    if (value.includes('\n')) {
      const eol = value.includes('\r\n') ? monaco.editor.EndOfLineSequence.CRLF : monaco.editor.EndOfLineSequence.LF;
      if (model.getEndOfLineSequence() !== eol) model.pushEOL(eol);
    }
    model.pushEditOperations(entry.editor.getSelections(), [{ range: model.getFullModelRange(), text: value }], () => null);
    model.pushStackElement();
    // A diff side gets a new document: caret back at the top, and the unchanged regions start collapsed again once the
    // new diff is in. Monaco otherwise carries "expanded" over from the old regions (all of them after an empty
    // comparison) and keeps the region around the caret open.
    if (entry.inDiff) {
      entry.editor.setPosition({ lineNumber: 1, column: 1 });
      entry.inDiff.collapseNext = true;
    }
  } finally {
    entry.applying = false;
  }
}

export function getValue(id) {
  return editors.get(id)?.editor.getValue() ?? '';
}

/** The current text as UTF-8 bytes; .NET receives it as a stream (IJSStreamReference), not one big message. */
export function getValueBytes(id) {
  return new TextEncoder().encode(getValue(id));
}

/** Language, read-only, font size and soft-wrap changes. Each property is optional. */
export function update(id, options) {
  const editor = editors.get(id)?.editor;
  if (!editor) return;
  if (options.language) monaco.editor.setModelLanguage(editor.getModel(), options.language);
  const changes = {};
  if (options.readOnly !== undefined && options.readOnly !== null) changes.readOnly = options.readOnly;
  if (options.fontSize) changes.fontSize = options.fontSize;
  if (options.wordWrap !== undefined && options.wordWrap !== null) changes.wordWrap = options.wordWrap ? 'on' : 'off';
  editor.updateOptions(changes);
}

const SEVERITY = { error: 'Error', warning: 'Warning', info: 'Info', hint: 'Hint' };

/**
 * Squiggles + hover messages. `markers` is [{ line, column, endLine?, endColumn?, message, severity }] with
 * 1-based lines and columns. Without an end, the marker covers the word at the position (or to the line end).
 */
export function setMarkers(id, markers) {
  const model = editors.get(id)?.editor.getModel();
  if (!model) return;
  const lineCount = model.getLineCount();
  const data = (markers ?? []).map((m) => {
    const line = Math.min(Math.max(m.line, 1), lineCount);
    const column = Math.max(m.column, 1);
    const word = m.endColumn ? null : model.getWordAtPosition({ lineNumber: line, column });
    return {
      startLineNumber: line,
      startColumn: column,
      endLineNumber: m.endLine ?? line,
      endColumn: m.endColumn ?? word?.endColumn ?? Math.max(model.getLineMaxColumn(line), column + 1),
      message: m.message,
      severity: monaco.MarkerSeverity[SEVERITY[m.severity] ?? 'Error'],
    };
  });
  monaco.editor.setModelMarkers(model, 'devtools', data);
  setInlineMessages(editors.get(id), markers ?? [], lineCount);
}

// Markers with `inline` text also tint their whole line and show the text after the line's end (injected text,
// like an IDE's "error lens"). Decorations are kept per editor and replaced on every call.
const EM_SPACE = String.fromCharCode(0x2003); // gap between the code and the message
function setInlineMessages(entry, markers, lineCount) {
  entry.inlineDecorations ??= entry.editor.createDecorationsCollection();
  const model = entry.editor.getModel();
  const decorations = [];
  for (const m of markers) {
    if (!m.inline) continue;
    const line = Math.min(Math.max(m.line, 1), lineCount);
    const kind = m.severity === 'warning' ? 'warning' : m.severity === 'error' ? 'error' : 'info';
    const end = model.getLineMaxColumn(line);
    decorations.push({
      range: new monaco.Range(line, 1, line, 1),
      options: { isWholeLine: true, className: `dt-line-${kind}`, linesDecorationsClassName: `dt-gutter-${kind}` },
    });
    decorations.push({
      range: new monaco.Range(line, end, line, end),
      // An empty range is "collapsed"; Monaco skips those unless showIfCollapsed is set.
      options: { showIfCollapsed: true, after: { content: `${EM_SPACE}${m.inline}`, inlineClassName: `dt-inline-${kind}` } },
    });
  }
  entry.inlineDecorations.set(decorations);
}

/**
 * Styled ranges without a message: [{ line, column, endColumn, className }], 1-based, one line each. Kept in their
 * own decoration collection and replaced on every call (the JSON Normalizer underlines renamed keys with it).
 * `layer` names a separate collection: a small, often-changing set (the Regex Checker's selected match) is replaced
 * without resending a large one (all its matches).
 */
export function setHighlights(id, highlights, layer = 'main') {
  const entry = editors.get(id);
  if (!entry) return;
  entry.layers ??= new Map();
  if (!entry.layers.has(layer)) entry.layers.set(layer, entry.editor.createDecorationsCollection());
  entry.layers.get(layer).set((highlights ?? []).map((h) => ({
    range: new monaco.Range(h.line, h.column, h.line, h.endColumn),
    options: { inlineClassName: h.className },
  })));
}

/** Inserts `text` at a 1-based position as one undoable edit. Reported back to .NET like typing. */
export function insertText(id, line, column, text) {
  const editor = editors.get(id)?.editor;
  if (!editor) return;
  editor.pushUndoStop();
  editor.executeEdits('devtools', [{ range: new monaco.Range(line, column, line, column), text, forceMoveMarkers: true }]);
  editor.pushUndoStop();
}

/** Replaces the selection with `text` (a paste), as one undoable edit. Reported back to .NET like typing. */
export function insertAtCursor(id, text) {
  const editor = editors.get(id)?.editor;
  if (!editor) return;
  editor.pushUndoStop();
  editor.executeEdits('devtools', editor.getSelections().map((range) => ({ range, text, forceMoveMarkers: true })));
  editor.pushUndoStop();
  editor.focus();
}

export function undo(id) {
  const editor = editors.get(id)?.editor;
  if (!editor) return;
  editor.focus();
  editor.trigger('devtools', 'undo', null);
}

export function revealLine(id, line, column = 1) {
  const editor = editors.get(id)?.editor;
  if (!editor) return;
  editor.setPosition({ lineNumber: line, column });
  editor.revealLineInCenter(line);
  editor.focus();
}

export function focus(id) {
  editors.get(id)?.editor.focus();
}

/** Scrolls a 1-based range into view (centred when it is off screen) without moving the caret or the focus. */
export function revealRange(id, line, column, endLine, endColumn) {
  const editor = editors.get(id)?.editor;
  if (!editor) return;
  editor.revealRangeInCenterIfOutsideViewport(new monaco.Range(line, column, endLine, endColumn));
}

/**
 * Inserts a snippet at the caret, in Monaco's snippet syntax: `(?<${1:name}>${2:…})` selects "name" first, and Tab
 * moves to the next placeholder. Focuses the editor. Reported back to .NET like typing.
 */
export function insertSnippet(id, snippet) {
  const editor = editors.get(id)?.editor;
  if (!editor) return;
  editor.focus();
  const controller = editor.getContribution('snippetController2');
  if (controller) controller.insert(snippet);
  else editor.trigger('devtools', 'type', { text: snippet.replace(/\$\{\d+:([^}]*)\}/g, '$1') });
}

/**
 * The caret right now, as [line, column], or null. The OnCursorChanged report is throttled (CURSOR_THROTTLE_MS), so
 * an action that acts on the caret just after the user moved it asks here instead.
 */
export function getPosition(id) {
  const p = editors.get(id)?.editor.getPosition();
  return p ? [p.lineNumber, p.column] : null;
}

/** True when an edit has not been reported yet (still inside the debounce). Cancels the pending report. */
export function takePending(id) {
  const entry = editors.get(id);
  if (!entry?.pending) return false;
  clearTimeout(entry.timer);
  entry.pending = false;
  return true;
}

export function dispose(id) {
  const entry = editors.get(id);
  untrack(id);
  entry?.editor.dispose(); // also disposes the model it created
}

// ---------- diff editor ----------
//
// Monaco draws the diff (both editors, filler rows, colours, overview ruler, inline view, collapsed regions, scroll
// sync), but it does not decide what changed: with `customDiff`, each diff is asked from .NET (DevTools.Core TextDiff),
// so the view, the "Change 2 of 3" counter, the stats and Copy as patch all agree, and Ignore case / line endings work
// (Monaco itself can only ignore leading and trailing whitespace).
//
// How: Monaco's diff view model gets its diff from a "diff provider" made by WorkerBasedDiffProviderFactoryService.
// We wrap that factory's createDiffProvider, so every provider first checks whether its two models belong to one of
// our custom diffs. Monaco awaits computeDiff and re-applies any edits made while it waited, so the provider can ask
// .NET and resolve when the answer arrives. Other diff editors keep Monaco's own worker diff.

const providers = new Set();
const customByOriginal = new Map(); // original model -> diff state

const createProvider = WorkerBasedDiffProviderFactoryService.prototype.createDiffProvider;
WorkerBasedDiffProviderFactoryService.prototype.createDiffProvider = function (options) {
  const inner = createProvider.call(this, options);
  const changed = new monaco.Emitter();
  const provider = {
    onDidChange: (listener, thisArg, disposables) => {
      const a = inner.onDidChange(listener, thisArg);
      const b = changed.event(listener, thisArg);
      const both = { dispose: () => { a.dispose(); b.dispose(); } };
      disposables?.push?.(both);
      return both;
    },
    computeDiff(original, modified, opts, token) {
      const d = customByOriginal.get(original);
      return d ? requestDiff(d, token) : inner.computeDiff(original, modified, opts, token);
    },
    setOptions: (o) => inner.setOptions?.(o),
    fire: () => changed.fire(),
    dispose() {
      providers.delete(provider);
      changed.dispose();
      inner.dispose();
    },
  };
  providers.add(provider);
  return provider;
};

/** Monaco recomputes after 200 ms; waiting 100 ms more makes it the spec's "300 ms after you stop typing". */
const EXTRA_DIFF_DELAY_MS = 100;

// Makes sure .NET has both texts (flushes pending change reports; messages to .NET arrive in order), then asks it for
// the diff. A newer request replaces an older one, which is then never answered (Monaco has moved on to the newer one).
function requestDiff(d, token) {
  return new Promise((resolve) => {
    clearTimeout(d.requestTimer);
    d.requestTimer = setTimeout(() => {
      if (token?.isCancellationRequested || d.disposed) return;
      flush(editors.get(d.originalId));
      flush(editors.get(d.modifiedId));
      const request = ++d.request;
      d.pending = { request, resolve, originalLength: d.models.original.getValueLength(), modifiedLength: d.models.modified.getValueLength() };
      d.dotnet.invokeMethodAsync('OnDiffRequested', d.id, request).catch(() => {});
    }, EXTRA_DIFF_DELAY_MS);
  });
}

/**
 * The answer to OnDiffRequested: `payload` = { request, leftLength, rightLength, current, blocks: [[l, lc, r, rc]],
 * segments: [[l, lc, r, rc, ...words]] } with 1-based lines; words are 6-tuples (left line, start column, end column,
 * right line, start column, end column). The lengths say which texts .NET compared: if they are not the models' texts
 * (an edit was still on its way), the request is made again.
 */
export function setDiff(id, payload) {
  const d = diffs.get(id);
  if (!d || !d.pending || d.pending.request !== payload.request) return;
  const pending = d.pending;
  if (payload.leftLength !== pending.originalLength || payload.rightLength !== pending.modifiedLength) {
    d.pending = null;
    requestDiff(d).then(pending.resolve);
    return;
  }
  d.pending = null;
  d.blocks = payload.blocks;
  d.segments = payload.segments;
  d.current = payload.current ?? -1;
  pending.resolve(toDocumentDiff(d, payload.segments));
  decorateBlocks(d);
}

function toDocumentDiff(d, segments) {
  const { original, modified } = d.models;
  const changes = segments.map((s) => {
    const [l, lc, r, rc] = s;
    const inner = [];
    if (lc === 0 || rc === 0) {
      inner.push(new RangeMapping(linesRange(original, l, lc), linesRange(modified, r, rc)));
    } else {
      for (let i = 4; i + 5 < s.length; i += 6) {
        inner.push(new RangeMapping(new monaco.Range(s[i], s[i + 1], s[i], s[i + 2]), new monaco.Range(s[i + 3], s[i + 4], s[i + 3], s[i + 5])));
      }
    }
    return new DetailedLineRangeMapping(new LineRange(l, l + lc), new LineRange(r, r + rc), inner);
  });
  return { changes, moves: [], identical: changes.length === 0, quitEarly: false };
}

// Whole lines [start, start + count) as a text range; an empty range just before `start` when count is 0.
function linesRange(model, start, count) {
  const last = model.getLineCount();
  const endOfText = new monaco.Range(last, model.getLineMaxColumn(last), last, model.getLineMaxColumn(last));
  if (count === 0) return start <= last ? new monaco.Range(start, 1, start, 1) : endOfText;
  const end = start + count;
  return end <= last ? new monaco.Range(start, 1, end, 1) : new monaco.Range(start, 1, last, model.getLineMaxColumn(last));
}

// The current change gets an accent bar on both sides; every change gets » (left gutter: apply to the right) and
// « (right side's gutter, between the panes: apply to the left). Side by side, rows are coloured by what they are:
// emerald added, rose removed, blue modified (Monaco only knows inserted and deleted; app.css hides its own line
// colours in that view and shows these instead, while the word highlights stay Monaco's).
function decorateBlocks(d) {
  const left = [];
  const right = [];
  const { original, modified } = d.models;
  for (const [l, lc, r, rc] of d.segments ?? []) {
    const kind = lc > 0 && rc > 0 ? 'dt-diff-mod' : lc > 0 ? 'dt-diff-del' : 'dt-diff-add';
    if (lc > 0) left.push({ range: new monaco.Range(l, 1, Math.min(l + lc - 1, original.getLineCount()), 1), options: { isWholeLine: true, className: kind } });
    if (rc > 0) right.push({ range: new monaco.Range(r, 1, Math.min(r + rc - 1, modified.getLineCount()), 1), options: { isWholeLine: true, className: kind } });
  }
  d.blocks.forEach(([l, lc, r, rc], index) => {
    const current = index === d.current;
    left.push(...blockDecorations(original, l, lc, current, 'dt-diff-apply-right', '» Apply this change to the right side'));
    right.push(...blockDecorations(modified, r, rc, current, 'dt-diff-apply-left', '« Apply this change to the left side'));
  });
  d.leftDecorations.set(left);
  d.rightDecorations.set(right);
}

function blockDecorations(model, start, count, current, glyph, hover) {
  const last = model.getLineCount();
  const anchor = Math.min(Math.max(count > 0 ? start : start - 1, 1), last);
  const result = [{
    range: new monaco.Range(anchor, 1, anchor, 1),
    options: { glyphMarginClassName: `dt-diff-apply ${glyph}`, glyphMarginHoverMessage: { value: hover } },
  }];
  if (current) {
    if (count > 0) {
      result.push({ range: new monaco.Range(start, 1, Math.min(start + count - 1, last), 1), options: { isWholeLine: true, linesDecorationsClassName: 'dt-diff-current' } });
    } else {
      result.push({ range: new monaco.Range(anchor, 1, anchor, 1), options: { isWholeLine: true, className: start > 1 ? 'dt-diff-current-after' : 'dt-diff-current-before' } });
    }
  }
  return result;
}

/**
 * Creates a diff editor. Both sides get their own editor id (reported in change and cursor callbacks), and the result
 * is { id, originalId, modifiedId }. Both sides are editable unless readOnly is set. With `customDiff`, the diff comes
 * from .NET (OnDiffRequested → setDiff).
 */
export function createDiff(element, dotnet, options = {}) {
  start(options.platform);
  const language = options.language ?? 'plaintext';
  const models = {
    original: monaco.editor.createModel(options.original ?? '', language),
    modified: monaco.editor.createModel(options.modified ?? '', language),
  };
  for (const [model, text] of [[models.original, options.original], [models.modified, options.modified]]) {
    if (text?.includes('\n')) model.setEOL(text.includes('\r\n') ? monaco.editor.EndOfLineSequence.CRLF : monaco.editor.EndOfLineSequence.LF);
  }
  const id = nextId++;
  const d = {
    id, dotnet, models, request: 0, pending: null, requestTimer: 0, blocks: [], current: -1, disposed: false,
    sideBySide: options.sideBySide ?? true, subscriptions: [],
  };
  if (options.customDiff) customByOriginal.set(models.original, d);

  const narrow = window.matchMedia('(max-width: 860px)');
  const diff = monaco.editor.createDiffEditor(element, {
    ...baseOptions(options),
    originalEditable: !(options.readOnly ?? false),
    renderSideBySide: d.sideBySide && !narrow.matches,
    useInlineViewWhenSpaceIsLimited: true,
    renderSideBySideInlineBreakpoint: 560,
    renderMarginRevertIcon: !options.customDiff,
    renderGutterMenu: false,
    glyphMargin: !!options.customDiff,
    ignoreTrimWhitespace: false,
    hideUnchangedRegions: hideOptions(options.hideUnchanged, options.contextLines),
    diffAlgorithm: 'advanced',
  });
  diff.setModel(models);
  d.diff = diff;
  const debounceMs = options.debounceMs ?? DEFAULT_DEBOUNCE_MS;
  const originalEntry = track(diff.getOriginalEditor(), dotnet, debounceMs);
  const modifiedEntry = track(diff.getModifiedEditor(), dotnet, debounceMs);
  if (options.reportCursor) {
    reportCursor(originalEntry);
    reportCursor(modifiedEntry);
  }
  originalEntry.inDiff = modifiedEntry.inDiff = d;
  d.subscriptions.push(diff.onDidUpdateDiff(() => {
    if (!d.collapseNext) return;
    d.collapseNext = false;
    diff.collapseAllUnchangedRegions();
  }));
  d.originalId = originalEntry.id;
  d.modifiedId = modifiedEntry.id;
  d.leftDecorations = diff.getOriginalEditor().createDecorationsCollection();
  d.rightDecorations = diff.getModifiedEditor().createDecorationsCollection();

  // » / « in the glyph margins apply that change.
  for (const [editor, toRight] of [[diff.getOriginalEditor(), true], [diff.getModifiedEditor(), false]]) {
    d.subscriptions.push(editor.onMouseDown((e) => {
      if (e.target.type !== monaco.editor.MouseTargetType.GUTTER_GLYPH_MARGIN) return;
      if (!e.target.element?.classList.contains(toRight ? 'dt-diff-apply-right' : 'dt-diff-apply-left')) return;
      const line = e.target.position?.lineNumber ?? 0;
      const index = d.blocks.findIndex(([l, lc, r, rc]) => {
        const [start, count] = toRight ? [l, lc] : [r, rc];
        return line === Math.max(count > 0 ? start : start - 1, 1);
      });
      if (index < 0) return;
      applyDiffChange(id, index, toRight);
      dotnet.invokeMethodAsync('OnDiffApplied', id, index, toRight).catch(() => {});
    }));
  }

  // Below 860 px the view switches to inline on its own; the chosen view comes back when there is room again.
  const onNarrow = () => diff.updateOptions({ renderSideBySide: d.sideBySide && !narrow.matches });
  narrow.addEventListener('change', onNarrow);
  d.subscriptions.push({ dispose: () => narrow.removeEventListener('change', onNarrow) });

  diffs.set(id, d);
  return { id, originalId: d.originalId, modifiedId: d.modifiedId };
}

function hideOptions(enabled, contextLines) {
  // An unchanged run longer than 2 × context lines hides what is between the context lines.
  return { enabled: !!enabled, contextLineCount: contextLines ?? 3, minimumLineCount: 1, revealLineCount: 20 };
}

/** Language, read-only, font size, side-by-side and collapse changes. Each property is optional. */
export function updateDiff(id, options) {
  const d = diffs.get(id);
  if (!d) return;
  if (options.language) {
    monaco.editor.setModelLanguage(d.models.original, options.language);
    monaco.editor.setModelLanguage(d.models.modified, options.language);
  }
  const changes = {};
  if (options.readOnly !== undefined && options.readOnly !== null) {
    changes.readOnly = options.readOnly;
    changes.originalEditable = !options.readOnly;
  }
  if (options.fontSize) changes.fontSize = options.fontSize;
  if (options.sideBySide !== undefined && options.sideBySide !== null) {
    d.sideBySide = options.sideBySide;
    changes.renderSideBySide = d.sideBySide && !window.matchMedia('(max-width: 860px)').matches;
  }
  if (options.hideUnchanged !== undefined && options.hideUnchanged !== null) {
    changes.hideUnchangedRegions = hideOptions(options.hideUnchanged, options.contextLines);
  }
  d.diff.updateOptions(changes);
}

/** Asks Monaco to compute the diff again (an ignore option changed in .NET; the texts did not). */
export function refreshDiff(id) {
  const d = diffs.get(id);
  if (!d) return;
  for (const p of providers) p.fire();
}

/** Marks change `index` as current (accent bar) and scrolls both sides to it. */
export function revealDiffChange(id, index) {
  const d = diffs.get(id);
  const block = d?.blocks[index];
  if (!block) return;
  d.current = index;
  decorateBlocks(d);
  const [l, lc, r, rc] = block;
  const left = d.diff.getOriginalEditor();
  const right = d.diff.getModifiedEditor();
  // Scroll the side that has lines; the diff editor keeps the other side in step.
  if (rc > 0 || lc === 0) right.revealLinesInCenter(r, Math.max(r, r + rc - 1));
  else left.revealLinesInCenter(l, Math.max(l, l + lc - 1));
  left.setPosition({ lineNumber: Math.min(Math.max(l, 1), d.models.original.getLineCount()), column: 1 });
  right.setPosition({ lineNumber: Math.min(Math.max(r, 1), d.models.modified.getLineCount()), column: 1 });
}

/** Scrolls both sides to 1-based lines (a semantic change row was clicked) and puts the caret on the right side. */
export function revealDiffLines(id, leftLine, rightLine) {
  const d = diffs.get(id);
  if (!d) return;
  const left = d.diff.getOriginalEditor();
  const right = d.diff.getModifiedEditor();
  left.setPosition({ lineNumber: leftLine, column: 1 });
  left.revealLineInCenter(leftLine);
  right.setPosition({ lineNumber: rightLine, column: 1 });
  right.revealLineInCenter(rightLine);
  right.focus();
}

/**
 * Copies change `index` from one side over the other: the target's lines are replaced with the source's, as one
 * edit on the target editor, so Ctrl/⌘+Z there undoes it. Reported to .NET like typing. Focuses the target.
 * `given` is the block as [left, leftCount, right, rightCount] (1-based) when the caller has it.
 */
export function applyDiffChange(id, index, toRight, given) {
  const d = diffs.get(id);
  // .NET passes the block from its own diff of the current texts: the one Monaco last drew may still be on its way.
  const block = given ?? d?.blocks[index];
  if (!d || !block) return false;
  const [l, lc, r, rc] = block;
  const [source, sourceStart, sourceCount] = toRight ? [d.models.original, l, lc] : [d.models.modified, r, rc];
  const target = toRight ? d.diff.getModifiedEditor() : d.diff.getOriginalEditor();
  const [targetStart, targetCount] = toRight ? [r, rc] : [l, lc];
  const lines = [];
  for (let i = sourceStart; i < sourceStart + sourceCount; i++) lines.push(source.getLineContent(i));
  const edit = replaceLinesEdit(target.getModel(), targetStart, targetCount, lines);
  target.pushUndoStop();
  target.executeEdits('devtools-diff', [edit]);
  target.pushUndoStop();
  target.focus();
  return true;
}

function replaceLinesEdit(model, start, count, lines) {
  const eol = model.getEOL();
  const last = model.getLineCount();
  const lastColumn = model.getLineMaxColumn(last);
  if (start + count <= last) {
    // Ends before the last line: replace whole lines, each with its line break.
    return { range: new monaco.Range(start, 1, start + count, 1), text: lines.map((line) => line + eol).join('') };
  }
  if (count === 0) {
    // Insert after the last line.
    return { range: new monaco.Range(last, lastColumn, last, lastColumn), text: lines.map((line) => eol + line).join('') };
  }
  if (lines.length === 0 && start > 1) {
    // Remove through the end, with the line break before the first removed line.
    return { range: new monaco.Range(start - 1, model.getLineMaxColumn(start - 1), last, lastColumn), text: '' };
  }
  return { range: new monaco.Range(start, 1, last, lastColumn), text: lines.join(eol) };
}

/** Focuses one side: 'left', 'right', or 'other' (the side that does not have the focus now; right when neither has). */
export function focusDiffSide(id, side) {
  const d = diffs.get(id);
  if (!d) return;
  const left = d.diff.getOriginalEditor();
  const right = d.diff.getModifiedEditor();
  const target = side === 'left' ? left : side === 'right' ? right : right.hasTextFocus() ? left : right;
  target.focus();
}

export function disposeDiff(id) {
  const d = diffs.get(id);
  if (!d) return;
  d.disposed = true;
  clearTimeout(d.requestTimer);
  customByOriginal.delete(d.models.original);
  d.subscriptions.forEach((s) => s.dispose());
  untrack(d.originalId);
  untrack(d.modifiedId);
  d.diff.dispose();
  d.models.original.dispose();
  d.models.modified.dispose();
  diffs.delete(id);
}

/** Lets a smoke test check that the bundle loaded without creating an editor. */
export function version() {
  return monaco.editor ? 'monaco-ok' : 'monaco-missing';
}
