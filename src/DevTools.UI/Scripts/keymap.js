// The GoLand-style keymap shared by every Monaco editor in the app (CodeEditor and DiffEditor).
//
// One table, three readers: this file binds it in Monaco, DevTools.Core/Shell/EditorKeymap.cs shows it in the
// shortcut help, and EditorKeymapSyncTests checks that the two list the same keys. Chords use the same
// spelling as KeyChord in .NET: "Mod" is Ctrl on Windows/Linux and ⌘ on macOS; "Ctrl" is the Control key on
// both. `mac` is only given where macOS differs.
//
// Every action is a built-in Monaco command, so it edits through Monaco's own edit operations and Ctrl+Z / ⌘Z
// undoes it like typing (the earlier Text Diff rewrote the text for a line move, which broke undo).

export const editorKeymap = [
  // duplicateSelection duplicates the selection, or the whole line when nothing is selected — GoLand's Ctrl+D.
  { label: 'Duplicate line', win: 'Mod+D', command: 'editor.action.duplicateSelection' },
  { label: 'Delete line', win: 'Mod+Y', mac: 'Mod+Backspace', command: 'editor.action.deleteLines' },
  { label: 'Move line up', win: 'Alt+Shift+ArrowUp', command: 'editor.action.moveLinesUpAction' },
  { label: 'Move line down', win: 'Alt+Shift+ArrowDown', command: 'editor.action.moveLinesDownAction' },
  { label: 'Extend selection', win: 'Mod+W', mac: 'Alt+ArrowUp', command: 'editor.action.smartSelect.expand' },
  { label: 'Shrink selection', win: 'Mod+Shift+W', mac: 'Alt+ArrowDown', command: 'editor.action.smartSelect.shrink' },
  { label: 'Toggle line comment', win: 'Mod+/', command: 'editor.action.commentLine' },
  { label: 'Go to matching brace', win: 'Ctrl+Shift+M', command: 'editor.action.jumpToBracket' },
  { label: 'Fold', win: 'Mod+-', command: 'editor.fold' },
  { label: 'Unfold', win: 'Mod+=', command: 'editor.unfold' },
  { label: 'Go to line', win: 'Mod+G', mac: 'Mod+L', command: 'editor.action.gotoLine' },
  { label: 'Find', win: 'Mod+F', command: 'actions.find' },
  { label: 'Replace', win: 'Mod+R', command: 'editor.action.startFindReplaceAction' },
  // Monaco's quick outline lists the document symbols: JSON keys for JSON, classes/functions elsewhere.
  { label: 'JSON structure outline', win: 'Mod+F12', command: 'editor.action.quickOutline' },
];

// Monaco defaults that the table above takes over on one platform but that would otherwise still fire on a
// key we now use for something else. Removing them keeps "one key, one action".
const removedDefaults = [
  // macOS: ⌥↑/⌥↓ move lines by default; in GoLand they extend/shrink the selection.
  { mac: 'Alt+ArrowUp', command: 'editor.action.moveLinesUpAction' },
  { mac: 'Alt+ArrowDown', command: 'editor.action.moveLinesDownAction' },
];

let applied = false;

/**
 * Binds the table in Monaco, once per page (Monaco keybinding rules are global to all editors).
 * `platform` is "mac" or "win" as decided by .NET (PlatformDetector), so the keys match the labels the shell
 * shows. Monaco has its own idea of the platform from navigator.userAgent; the desktop window sets a real user
 * agent so the two agree (see DevTools.Desktop/Program.cs).
 */
export function applyKeymap(monaco, platform) {
  if (applied) return;
  applied = true;

  const mac = platform === 'mac';
  const rules = [];
  for (const row of editorKeymap) {
    const chord = mac ? row.mac ?? row.win : row.win;
    rules.push({ keybinding: toKeybinding(monaco, chord, mac), command: row.command });
  }
  for (const row of removedDefaults) {
    const chord = mac ? row.mac : row.win;
    if (chord) rules.push({ keybinding: toKeybinding(monaco, chord, mac), command: '-' + row.command });
  }
  monaco.editor.addKeybindingRules(rules);
}

// "Mod+Shift+W" → monaco.KeyMod.CtrlCmd | monaco.KeyMod.Shift | monaco.KeyCode.KeyW
function toKeybinding(monaco, chord, mac) {
  const { KeyMod, KeyCode } = monaco;
  let result = 0;
  for (const part of chord.split('+')) {
    switch (part) {
      // CtrlCmd is ⌘ on macOS and Ctrl elsewhere — exactly our "Mod".
      case 'Mod': result |= KeyMod.CtrlCmd; break;
      // WinCtrl is the Control key on macOS; elsewhere Control is CtrlCmd (WinCtrl would be the Windows key).
      case 'Ctrl': result |= mac ? KeyMod.WinCtrl : KeyMod.CtrlCmd; break;
      case 'Alt': result |= KeyMod.Alt; break;
      case 'Shift': result |= KeyMod.Shift; break;
      default: result |= keyCode(KeyCode, part);
    }
  }
  return result;
}

const namedKeys = {
  '/': 'Slash', '-': 'Minus', '=': 'Equal', ',': 'Comma', '.': 'Period', ';': 'Semicolon',
  ArrowUp: 'UpArrow', ArrowDown: 'DownArrow', ArrowLeft: 'LeftArrow', ArrowRight: 'RightArrow',
  Backspace: 'Backspace', Delete: 'Delete', Enter: 'Enter', Escape: 'Escape', Tab: 'Tab', Space: 'Space',
};

function keyCode(KeyCode, key) {
  const name = namedKeys[key]
    ?? (/^[A-Z]$/.test(key) ? 'Key' + key : null)
    ?? (/^\d$/.test(key) ? 'Digit' + key : null)
    ?? (/^F\d{1,2}$/.test(key) ? key : null);
  const code = name && KeyCode[name];
  if (code === undefined || code === null) throw new Error(`keymap.js: unknown key "${key}"`);
  return code;
}
