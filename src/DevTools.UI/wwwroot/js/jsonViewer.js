// Browser half of the JSON Viewer page (Tools/JsonViewer). ViewerInterop.cs imports this module.
// It reads files (picker and drag-and-drop anywhere on the page), reads and writes the clipboard, takes a paste
// into the focused tree (a paste event needs no clipboard permission), keeps arrow keys in the tree from
// scrolling it, scrolls the selected row into view, and lets the user drag the split divider. Text going to .NET
// is kept here and pulled as a stream (takeText), because one SignalR message from the browser is capped at 32 KB.

const ROW_HEIGHT = 24;

let dotnet = null;
let maxBytes = 50 * 1024 * 1024;
let pending = new Uint8Array(0);
let dragDepth = 0;
const cleanups = [];

export function init(callbacks, options) {
  dispose();
  dotnet = callbacks;
  maxBytes = options?.maxBytes ?? maxBytes;
  listen(document, 'dragenter', onDragEnter);
  listen(document, 'dragover', onDragOver);
  listen(document, 'dragleave', onDragLeave);
  listen(document, 'drop', onDrop);
  listen(document, 'pointerdown', onDividerDown);
  listen(document, 'dblclick', onDividerDoubleClick);
  listen(document, 'keydown', onTreeKeyDown);
  listen(document, 'paste', onPaste);
  document.documentElement.dataset.jsonViewerReady = 'true';
}

export function dispose() {
  while (cleanups.length) cleanups.pop()();
  dotnet = null;
  dragDepth = 0;
  setDragging(false);
  delete document.documentElement.dataset.jsonViewerReady;
}

function listen(target, type, handler) {
  target.addEventListener(type, handler);
  cleanups.push(() => target.removeEventListener(type, handler));
}

// ---------- files ----------

export function openFile() {
  const input = document.createElement('input');
  input.type = 'file';
  input.accept = '.json,.jsonc,.txt,application/json,text/plain';
  input.addEventListener('change', () => {
    if (input.files?.[0]) loadFile(input.files[0]);
  });
  input.click();
}

async function loadFile(file) {
  if (!dotnet) return;
  if (file.size > maxBytes) {
    await dotnet.invokeMethodAsync('OnFileRejected', `File too large (${(file.size / 1048576).toFixed(1)} MB). The limit is ${Math.round(maxBytes / 1048576)} MB.`);
    return;
  }

  const bytes = new Uint8Array(await file.arrayBuffer());
  const bom = bytes.length >= 3 && bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf;
  const body = bom ? bytes.subarray(3) : bytes;
  if (!isText(body)) {
    await dotnet.invokeMethodAsync('OnFileRejected', `Not a text file: ${file.name}`);
    return;
  }

  pending = body;
  await dotnet.invokeMethodAsync('OnFileLoaded', file.name, file.size);
}

// Any extension is fine if the content is UTF-8 text: no NUL bytes, and it decodes without errors.
function isText(bytes) {
  if (bytes.subarray(0, 8192).includes(0)) return false;
  try {
    new TextDecoder('utf-8', { fatal: true }).decode(bytes);
    return true;
  } catch {
    return false;
  }
}

/** The bytes waiting for .NET (file, paste or clipboard); .NET reads them as a stream. Cleared after reading. */
export function takeText() {
  const bytes = pending;
  pending = new Uint8Array(0);
  return bytes;
}

// ---------- drag and drop (anywhere on the page) ----------

const hasFiles = (e) => Array.from(e.dataTransfer?.types ?? []).includes('Files');

function onDragEnter(e) {
  if (!hasFiles(e)) return;
  dragDepth++;
  setDragging(true);
}

function onDragOver(e) {
  if (!hasFiles(e)) return;
  e.preventDefault(); // allows the drop
  e.dataTransfer.dropEffect = 'copy';
}

function onDragLeave(e) {
  if (!hasFiles(e)) return;
  dragDepth = Math.max(0, dragDepth - 1);
  if (dragDepth === 0) setDragging(false);
}

function onDrop(e) {
  if (!hasFiles(e)) return;
  e.preventDefault(); // the browser would otherwise open the file instead of the app
  dragDepth = 0;
  setDragging(false);
  const file = e.dataTransfer.files?.[0];
  if (file) loadFile(file);
}

function setDragging(on) {
  document.querySelector('.vw-page')?.classList.toggle('is-dragging', on);
}

// ---------- clipboard ----------

/** Reads clipboard text into `pending`. False when the browser blocks it (permission, or not a secure context). */
export async function readClipboard() {
  try {
    if (!navigator.clipboard?.readText) return false;
    const text = await navigator.clipboard.readText();
    pending = new TextEncoder().encode(text);
    return true;
  } catch {
    return false;
  }
}

export async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    // Older webviews or a denied permission: the hidden-textarea fallback still works on a user gesture.
    const area = document.createElement('textarea');
    area.value = text;
    area.style.position = 'fixed';
    area.style.opacity = '0';
    document.body.appendChild(area);
    area.select();
    const ok = document.execCommand('copy');
    area.remove();
    return ok;
  }
}

// Mod+V with the tree (or the empty state) focused: the browser hands the text to the paste event, no permission needed.
function onPaste(e) {
  const target = e.target instanceof Element ? e.target : null;
  if (!dotnet || !target?.closest('.vw-tree, .vw-empty')) return;
  const text = e.clipboardData?.getData('text/plain');
  if (!text) return;
  e.preventDefault();
  pending = new TextEncoder().encode(text);
  dotnet.invokeMethodAsync('OnTreePaste');
}

// ---------- tree ----------

// Arrow keys, Home and End move the selection (handled by Blazor); stop them scrolling the tree as well.
function onTreeKeyDown(e) {
  if (!(e.target instanceof Element) || !e.target.closest('.vw-tree')) return;
  if (['ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Home', 'End'].includes(e.key) && !e.ctrlKey && !e.metaKey && !e.altKey) {
    e.preventDefault();
  }
}

/** Scrolls the virtualized tree so row `row` is visible (rows may not exist in the DOM yet), then focuses it. */
export function revealRow(row, focus) {
  const tree = document.querySelector('.vw-tree');
  if (!tree) return;
  const top = row * ROW_HEIGHT;
  const pad = parseFloat(getComputedStyle(tree).paddingTop) || 0;
  if (top + pad < tree.scrollTop) tree.scrollTop = top;
  else if (top + pad + ROW_HEIGHT > tree.scrollTop + tree.clientHeight) tree.scrollTop = top + pad + ROW_HEIGHT - tree.clientHeight + pad;
  if (focus) tree.focus({ preventScroll: true });
}

export function focusSearch() {
  const input = document.getElementById('vw-q');
  input?.focus();
  input?.select();
}

// ---------- resizable split ----------

// Dragging .vw-divider sets the inspector's width (a CSS variable on .vw-split). Double-click resets it.
function onDividerDown(e) {
  const divider = e.target.closest?.('.vw-divider');
  if (!divider || e.button !== 0) return;
  const split = divider.closest('.vw-split');
  if (!split) return;
  e.preventDefault();
  divider.setPointerCapture(e.pointerId);
  const rect = split.getBoundingClientRect();
  const move = (ev) => {
    const width = Math.min(Math.max(rect.right - ev.clientX, 260), rect.width - 320);
    split.style.setProperty('--side-w', `${Math.round(width)}px`);
  };
  const up = () => {
    divider.removeEventListener('pointermove', move);
    divider.removeEventListener('pointerup', up);
  };
  divider.addEventListener('pointermove', move);
  divider.addEventListener('pointerup', up);
}

function onDividerDoubleClick(e) {
  const split = e.target.closest?.('.vw-divider')?.closest('.vw-split');
  split?.style.removeProperty('--side-w');
}
