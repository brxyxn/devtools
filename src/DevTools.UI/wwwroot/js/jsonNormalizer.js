// Browser half of the JSON Normalizer page (Tools/JsonNormalizer). NormalizerInterop.cs imports this module.
// It reads files (picker and drag-and-drop anywhere on the page), reads and writes the clipboard, saves the output,
// and lets the user drag the split divider. Text going to .NET is kept here and pulled as a stream (takeText),
// because one SignalR message from the browser is capped at 32 KB.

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
  document.documentElement.dataset.jsonNormalizerReady = 'true';
}

export function dispose() {
  while (cleanups.length) cleanups.pop()();
  dotnet = null;
  dragDepth = 0;
  setDragging(false);
  delete document.documentElement.dataset.jsonNormalizerReady;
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
  await dotnet.invokeMethodAsync('OnFileLoaded', file.name, file.size, bom);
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

/** The bytes waiting for .NET (file or clipboard); .NET reads them as a stream. Cleared after reading. */
export function takeText() {
  const bytes = pending;
  pending = new Uint8Array(0);
  return bytes;
}

/**
 * Saves `text` as `name`. With `preferPicker` (the desktop window) and the File System Access API available
 * (WebView2, Chromium), a save dialog asks where; otherwise the browser downloads the file as usual.
 * Returns 'saved', 'downloaded' or 'cancelled'.
 */
export async function download(name, text, preferPicker) {
  if (preferPicker && typeof window.showSaveFilePicker === 'function') {
    try {
      const handle = await window.showSaveFilePicker({
        suggestedName: name,
        types: [{ description: 'JSON', accept: { 'application/json': ['.json'] } }],
      });
      const writable = await handle.createWritable();
      await writable.write(text);
      await writable.close();
      return 'saved';
    } catch (e) {
      if (e?.name === 'AbortError') return 'cancelled';
      // Not allowed here (permissions, sandbox): fall back to a plain download.
    }
  }

  const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }));
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
  return 'downloaded';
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
  document.querySelector('.jn-page')?.classList.toggle('is-dragging', on);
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

// ---------- resizable split ----------

// Dragging .jn-divider sets the input pane's width (a CSS variable on .jn-split). Double-click resets it to half.
function onDividerDown(e) {
  const divider = e.target.closest?.('.jn-divider');
  if (!divider || e.button !== 0) return;
  const split = divider.closest('.jn-split');
  if (!split) return;
  e.preventDefault();
  divider.setPointerCapture(e.pointerId);
  const rect = split.getBoundingClientRect();
  const move = (ev) => {
    const width = Math.min(Math.max(ev.clientX - rect.left, 240), rect.width - 240);
    split.style.setProperty('--input-w', `${Math.round(width)}px`);
  };
  const up = () => {
    divider.removeEventListener('pointermove', move);
    divider.removeEventListener('pointerup', up);
  };
  divider.addEventListener('pointermove', move);
  divider.addEventListener('pointerup', up);
}

function onDividerDoubleClick(e) {
  const split = e.target.closest?.('.jn-divider')?.closest('.jn-split');
  split?.style.removeProperty('--input-w');
}
