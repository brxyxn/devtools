// Browser half of the UUID Generator (Tools/Uuid). UuidInterop.cs imports this module.
// It takes a dropped .txt / .csv (anywhere on the page) for "validate many", reads and writes the clipboard, and saves
// the list as a .txt. A dropped file's bytes are kept here and pulled by .NET as a stream (takeBytes), because one
// SignalR message from the browser is capped at 32 KB.

let dotnet = null;
let maxBytes = 5 * 1024 * 1024;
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
  document.documentElement.dataset.uuidReady = 'true';
}

export function dispose() {
  while (cleanups.length) cleanups.pop()();
  dotnet = null;
  dragDepth = 0;
  setDragging(false);
  pending = new Uint8Array(0);
  delete document.documentElement.dataset.uuidReady;
}

function listen(target, type, handler) {
  target.addEventListener(type, handler);
  cleanups.push(() => target.removeEventListener(type, handler));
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

async function onDrop(e) {
  if (!hasFiles(e)) return;
  e.preventDefault(); // the browser would otherwise open the file instead of the app
  dragDepth = 0;
  setDragging(false);
  const file = e.dataTransfer.files?.[0];
  if (!file || !dotnet) return;
  if (!/\.(txt|csv)$/i.test(file.name)) {
    await dotnet.invokeMethodAsync('OnFileRejected', file.name, file.size, 'type');
    return;
  }
  if (file.size > maxBytes) {
    await dotnet.invokeMethodAsync('OnFileRejected', file.name, file.size, 'size');
    return;
  }
  pending = new Uint8Array(await file.arrayBuffer());
  await dotnet.invokeMethodAsync('OnFileDropped', file.name, file.size);
}

function setDragging(on) {
  document.querySelector('.uu-page')?.classList.toggle('is-dragging', on);
}

/** The dropped file's bytes; .NET reads them as a stream. Cleared after reading. */
export function takeBytes() {
  const bytes = pending;
  pending = new Uint8Array(0);
  return bytes;
}

// ---------- clipboard ----------

/** Clipboard text (first 4 KB: a UUID is far shorter), or null when the browser blocks it. */
export async function readClipboard() {
  try {
    if (!navigator.clipboard?.readText) return null;
    const text = await navigator.clipboard.readText();
    return text.slice(0, 4096);
  } catch {
    return null;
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

// ---------- download ----------

/**
 * Saves `text` as `name`. With `preferPicker` (the desktop window) and the File System Access API available
 * (WebView2, Chromium), a save dialog asks where; otherwise the browser downloads the file as usual.
 * Returns 'saved', 'downloaded' or 'cancelled'.
 */
export async function download(name, text, preferPicker) {
  const blob = new Blob([text], { type: 'text/plain;charset=utf-8' });
  if (preferPicker && typeof window.showSaveFilePicker === 'function') {
    try {
      const handle = await window.showSaveFilePicker({ suggestedName: name, types: [{ description: 'Text', accept: { 'text/plain': ['.txt'] } }] });
      const writable = await handle.createWritable();
      await writable.write(blob);
      await writable.close();
      return 'saved';
    } catch (e) {
      if (e?.name === 'AbortError') return 'cancelled';
      // Not allowed here (permissions, sandbox): fall back to a plain download.
    }
  }

  const url = URL.createObjectURL(blob);
  const a = document.createElement('a');
  a.href = url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
  return 'downloaded';
}
