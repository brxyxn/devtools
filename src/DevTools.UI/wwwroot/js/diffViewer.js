// Browser half of the Diff Viewer page (Tools/DiffViewer). DiffInterop.cs imports this module.
// It reads files for one side (picker, or drag-and-drop onto that half of the page; two files dropped together fill
// both sides), highlights the side a file is dragged over, and reads and writes the clipboard. Text going to .NET is
// kept here per side and pulled as a stream (takeText), because one SignalR message from the browser is capped at 32 KB.
// Typing and pasting inside the editors is Monaco's own; the diff itself is drawn by codeEditor.js.

let dotnet = null;
let maxBytes = 25 * 1024 * 1024;
const pending = { left: new Uint8Array(0), right: new Uint8Array(0) };
let dragDepth = 0;
const cleanups = [];

export function init(callbacks, options) {
  dispose();
  dotnet = callbacks;
  maxBytes = options?.maxBytes ?? maxBytes;
  // Capture phase: Monaco would otherwise take a file dropped on an editor and insert its name or contents itself.
  listen(document, 'dragenter', onDragEnter, true);
  listen(document, 'dragover', onDragOver, true);
  listen(document, 'dragleave', onDragLeave, true);
  listen(document, 'drop', onDrop, true);
  document.documentElement.dataset.diffViewerReady = 'true';
}

export function dispose() {
  while (cleanups.length) cleanups.pop()();
  dotnet = null;
  dragDepth = 0;
  setDragging(null);
  delete document.documentElement.dataset.diffViewerReady;
}

function listen(target, type, handler, capture) {
  target.addEventListener(type, handler, capture);
  cleanups.push(() => target.removeEventListener(type, handler, capture));
}

// ---------- files ----------

export function openFile(side) {
  const input = document.createElement('input');
  input.type = 'file';
  input.addEventListener('change', () => {
    if (input.files?.[0]) loadFile(input.files[0], side);
  });
  input.click();
}

async function loadFile(file, side) {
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

  pending[side] = body;
  await dotnet.invokeMethodAsync('OnFileLoaded', side, file.name, file.size);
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

/** The bytes waiting for .NET for one side; .NET reads them as a stream. Cleared after reading. */
export function takeText(side) {
  const bytes = pending[side];
  pending[side] = new Uint8Array(0);
  return bytes;
}

// ---------- drag and drop ----------

const hasFiles = (e) => Array.from(e.dataTransfer?.types ?? []).includes('Files');

// The side under the pointer: the half of the comparison area it is over (left or right of its middle).
function sideAt(e) {
  const area = document.querySelector('.df-main');
  if (!area) return 'left';
  const box = area.getBoundingClientRect();
  return e.clientX < box.left + box.width / 2 ? 'left' : 'right';
}

function onDragEnter(e) {
  if (!hasFiles(e) || !document.querySelector('.df-page')) return;
  dragDepth++;
  setDragging(sideAt(e));
}

function onDragOver(e) {
  if (!hasFiles(e) || !document.querySelector('.df-page')) return;
  e.preventDefault(); // allows the drop
  e.stopPropagation();
  e.dataTransfer.dropEffect = 'copy';
  setDragging(sideAt(e));
}

function onDragLeave(e) {
  if (!hasFiles(e) || !document.querySelector('.df-page')) return;
  dragDepth = Math.max(0, dragDepth - 1);
  if (dragDepth === 0) setDragging(null);
}

async function onDrop(e) {
  if (!hasFiles(e) || !document.querySelector('.df-page')) return;
  e.preventDefault(); // the browser would otherwise open the file instead of the app
  e.stopPropagation(); // and Monaco would insert it
  dragDepth = 0;
  setDragging(null);
  const files = Array.from(e.dataTransfer.files ?? []);
  if (files.length >= 2) {
    // Two files at once: the first on the left, the second on the right, one after the other.
    await loadFile(files[0], 'left');
    await loadFile(files[1], 'right');
  } else if (files.length === 1) {
    await loadFile(files[0], sideAt(e));
  }
}

function setDragging(side) {
  const page = document.querySelector('.df-page');
  if (!page) return;
  page.classList.toggle('is-drag-left', side === 'left');
  page.classList.toggle('is-drag-right', side === 'right');
}

// ---------- clipboard ----------

/** Reads clipboard text into the side's held text. False when the browser blocks it (permission, or not a secure context). */
export async function readClipboard(side) {
  try {
    if (!navigator.clipboard?.readText) return false;
    const text = await navigator.clipboard.readText();
    pending[side] = new TextEncoder().encode(text);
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
