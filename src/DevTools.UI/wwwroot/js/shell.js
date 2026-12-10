// Browser half of the shell: one keyboard listener for the whole app, and the theme on <html>.
// Loaded by ShellInterop.cs with a dynamic import(). It holds no decisions of its own: .NET sends the list of
// bindings (built from the same actions the palette and shortcut help show) and handles every match.
//
// Why JS at all? A key handler must call preventDefault() synchronously, before the browser acts on Ctrl+K or
// F1. Blazor Server handlers run on the server after a network hop, too late to cancel the default action.

let dotnet = null;
let platform = 'win';
let bindings = [];
let themePreference = 'dark';
let desktopKeyboard = false;
let allowDevTools = false;
const lightQuery = window.matchMedia('(prefers-color-scheme: light)');
// Same breakpoint as the @media (max-width: 860px) block in app.css: below it the sidebar is a drawer.
const narrowQuery = window.matchMedia('(max-width: 860px)');

export function init(callbacks, options) {
  dotnet = callbacks;
  platform = options.platform;
  bindings = options.bindings;
  // Capture phase: the shell sees keys before Monaco or any other component can stop them.
  window.addEventListener('keydown', onKeyDown, true);
  // Desktop window only (v1.14.0): the browser's own shortcuts are cancelled. Registered after onKeyDown, so a
  // DevTools binding has already handled its key by the time this listener looks at it.
  desktopKeyboard = options.desktopKeyboard === true;
  allowDevTools = options.allowDevTools === true;
  if (desktopKeyboard) {
    window.addEventListener('keydown', onBrowserShortcut, true);
    for (const type of mouseHistoryEvents) window.addEventListener(type, onMouseHistory, true);
    document.documentElement.dataset.desktopKeyboard = 'true';
  }
  lightQuery.addEventListener('change', onSystemThemeChange);
  narrowQuery.addEventListener('change', onNarrowChange);
  // The prerendered page looks ready before its handlers are; end-to-end tests wait for this marker.
  document.documentElement.dataset.interactive = 'true';
  return setTheme(options.themePreference);
}

export function dispose() {
  window.removeEventListener('keydown', onKeyDown, true);
  window.removeEventListener('keydown', onBrowserShortcut, true);
  for (const type of mouseHistoryEvents) window.removeEventListener(type, onMouseHistory, true);
  delete document.documentElement.dataset.desktopKeyboard;
  lightQuery.removeEventListener('change', onSystemThemeChange);
  narrowQuery.removeEventListener('change', onNarrowChange);
  delete document.documentElement.dataset.interactive;
  dotnet = null;
}

export function setBindings(list) {
  bindings = list;
}

// "dark" | "light" | "system" → sets <html data-theme> and returns the theme actually shown.
export function setTheme(preference) {
  themePreference = preference;
  const resolved = preference === 'system' ? (lightQuery.matches ? 'light' : 'dark') : preference;
  document.documentElement.dataset.theme = resolved;
  document.documentElement.dataset.themePref = preference;
  return resolved;
}

export function isNarrow() {
  return narrowQuery.matches;
}

// Moves focus without scrolling; used to give focus back to the top bar toggle when the drawer closes.
export function focusById(id) {
  document.getElementById(id)?.focus({ preventScroll: true });
}

export function scrollToId(id) {
  document.getElementById(id)?.scrollIntoView({ block: 'start' });
}

function onSystemThemeChange() {
  if (themePreference === 'system') {
    dotnet?.invokeMethodAsync('OnResolvedThemeChanged', setTheme('system'));
  }
}

// The top bar toggle's label ("Collapse sidebar" / "Open navigation") depends on the width, so .NET is told.
function onNarrowChange(e) {
  dotnet?.invokeMethodAsync('OnNarrowChanged', e.matches);
}

// Something modal is open: palette, shortcut help, Settings drawer, or the narrow-layout navigation drawer.
function anyOverlay() {
  return document.querySelector('.overlay, .drawer-wrap, .app.is-nav-open') !== null;
}

function inTextField(e) {
  const t = e.composedPath()[0];
  // The themed Select is a div with role="combobox": letters pick options there, so it counts as a field.
  return t instanceof HTMLElement &&
    (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName) || t.getAttribute('role') === 'combobox');
}

function onKeyDown(e) {
  if (!dotnet || e.isComposing) return;

  if (e.key === 'Escape') {
    // An open combobox list closes first (Blazor handles it); the drawer around it stays open.
    if (e.target instanceof Element && e.target.closest('.combo.is-open')) return;
    if (anyOverlay()) {
      e.preventDefault();
      e.stopPropagation();
      dotnet.invokeMethodAsync('OnEscape');
    }
    return;
  }

  // The palette's and comboboxes' lists move with ↑/↓, handled by Blazor; stop the caret jumping to the start/end
  // of the input. On a themed Select, Space, Home and End are its keys too, not page scrolling.
  const inCombo = e.target instanceof Element && e.target.closest('.combo');
  const selectKey = inCombo && inCombo.classList.contains('combo-select') && [' ', 'Home', 'End'].includes(e.key);
  if (((e.key === 'ArrowUp' || e.key === 'ArrowDown') && (e.target.id === 'palette-q' || inCombo)) || selectKey) {
    e.preventDefault();
    return;
  }

  const combo = comboFromEvent(e);
  const overlay = anyOverlay();
  const field = inTextField(e);
  const match = bindings.find(b => b.combo === combo && (b.global || !overlay) && (b.inTextFields || !field));
  if (!match) return;

  e.preventDefault();
  e.stopPropagation();
  if (!e.repeat) dotnet.invokeMethodAsync('OnShortcut', match.id);
}

// ---- Desktop window: browser shortcuts off (v1.14.0) -------------------------------------------------------------
// The desktop app is a WebView (WebView2 on Windows, WKWebView on macOS), and Photino.NET 4.0.16 has no switch for
// WebView2's AreBrowserAcceleratorKeysEnabled. So the page cancels them: WebView2 skips its accelerator when the page
// calls preventDefault() on the keydown. Go analogy: a last middleware that drops the requests no route took.
// preventDefault() only, never stopPropagation(): Blazor's @onkeydown handlers and Monaco still see every key.

// Canonical combos (comboFromEvent) cancelled everywhere. Mod is Ctrl on Windows/Linux and ⌘ on macOS.
const browserKeys = new Set([
  'Mod+P', 'Mod+Shift+P', // print
  'F5', 'Shift+F5', 'Mod+F5', 'Mod+R', 'Mod+Shift+R', // reload
  'Mod+W', 'Mod+F4', 'Mod+Shift+W', // close
  'Mod+N', 'Mod+Shift+N', 'Mod+T', 'Mod+Shift+T', // new window / tab (Ctrl+N is DevTools' New on the tools that bind it)
  'Mod+S', 'Mod+O', 'Mod+U', // save page, open file, view source (when the tool does not bind them)
  'Mod+=', 'Mod+Shift+=', 'Mod++', 'Mod+-', 'Mod+Shift+-', 'Mod+0', // page zoom (Mermaid binds its own Mod+0)
  'Mod+J', 'Mod+D', 'Mod+Shift+Delete', 'Mod+Shift+O', // downloads, bookmark, clear data, bookmarks
  'Alt+Home', 'BrowserBack', 'BrowserForward', 'BrowserRefresh', 'BrowserHome', 'BrowserSearch',
]);

// Windows/Linux only: ⌘H hides the app on macOS, so Ctrl+H (history) is only cancelled outside macOS.
const browserKeysWin = new Set(['Mod+H', 'Mod+Shift+H']);

// Find: Monaco uses these for find / replace / go to line, so they are left alone inside an editor.
const findKeys = new Set(['Mod+F', 'Mod+G', 'Mod+Shift+G', 'F3', 'Shift+F3', 'Mod+H']);

// History: Alt+←/→ go back/forward in Chromium. On macOS ⌥←/→ move by word in a text field, so they are left there.
const historyKeys = new Set(['Alt+ArrowLeft', 'Alt+ArrowRight']);

// The WebView's DevTools; kept in Development builds (Program.cs enables DevTools there too).
const devToolsKeys = new Set(['F12', 'Mod+Shift+I', 'Mod+Shift+J', 'Mod+Shift+C', 'Mod+Alt+I', 'Mod+Alt+J', 'Mod+Alt+C']);

function inEditor(e) {
  const t = e.composedPath()[0];
  return t instanceof Element && t.closest('.monaco-editor') !== null;
}

// True when the key is one of the browser's own shortcuts that the desktop window cancels.
function isBrowserShortcut(e) {
  const combo = comboFromEvent(e);
  const mac = platform === 'mac';
  if (findKeys.has(combo) && !(mac && combo === 'Mod+H')) return !inEditor(e);
  if (historyKeys.has(combo)) return !(mac && inTextField(e));
  if (devToolsKeys.has(combo)) return !allowDevTools;
  if (!mac && browserKeysWin.has(combo)) return true;
  return browserKeys.has(combo);
}

function onBrowserShortcut(e) {
  if (e.defaultPrevented || e.isComposing) return; // a DevTools shortcut already took it
  if (isBrowserShortcut(e)) e.preventDefault();
}

// Mouse buttons 3 and 4 are back and forward; Chromium navigates on their mouseup unless the page cancels it.
const mouseHistoryEvents = ['mousedown', 'mouseup', 'auxclick'];

function onMouseHistory(e) {
  if (e.button === 3 || e.button === 4) {
    e.preventDefault();
    e.stopPropagation();
  }
}

// Builds the canonical form that KeyChord.Canonical produces in .NET: modifiers Mod, Ctrl, Alt, Shift, then
// the key. Mod is ⌘ on macOS and Ctrl elsewhere; on macOS the Control key stays "Ctrl".
// Physical key codes (KeyA, Digit1) are used for letters and digits, because with Alt/⌥ held e.key is a
// special character on macOS (⌥1 types "¡").
export function comboFromEvent(e) {
  if (e.key === '?' && !e.ctrlKey && !e.metaKey && !e.altKey) return '?';

  const mac = platform === 'mac';
  const parts = [];
  if (mac ? e.metaKey : e.ctrlKey) parts.push('Mod');
  if (mac && e.ctrlKey) parts.push('Ctrl');
  if (!mac && e.metaKey) parts.push('Meta'); // the Windows key: never bound
  if (e.altKey) parts.push('Alt');
  if (e.shiftKey) parts.push('Shift');
  parts.push(keyName(e));
  return parts.join('+');
}

const codeNames = {
  Slash: '/', Comma: ',', Period: '.', Minus: '-', Equal: '=', BracketLeft: '[', BracketRight: ']',
  Semicolon: ';', Quote: "'", Backquote: '`', Backslash: '\\', Space: 'Space',
};

function keyName(e) {
  if (/^Key[A-Z]$/.test(e.code)) return e.code.slice(3);
  if (/^Digit\d$/.test(e.code)) return e.code.slice(5);
  if (codeNames[e.code]) return codeNames[e.code];
  return e.key.length === 1 ? e.key.toUpperCase() : e.key;
}
