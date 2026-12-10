// Browser half of the Base64 page (Tools/Base64). Base64Interop.cs imports this module.
// It reads files of any type (picker and drag-and-drop anywhere on the page), reads and writes the clipboard, holds
// the decoded bytes as a Blob for the preview, download and "Copy image", and lets the user drag the split divider.
// Bytes going to .NET are kept here and pulled as a stream (takeBytes), because one SignalR message from the browser
// is capped at 32 KB. Bytes coming from .NET arrive as a stream too (setOutput).

let dotnet = null;
let maxBytes = 50 * 1024 * 1024;
let pending = new Uint8Array(0);
let dragDepth = 0;
let fileUrl = null; // object URL of the opened image file, for the thumbnail next to "Input · Image"
let output = null;  // { blob, url }: the decoded bytes
let outputVersion = 0;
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
  document.documentElement.dataset.base64Ready = 'true';
  // Whether a PDF can be shown in a frame. Without a viewer (headless Chromium, Chrome set to "Download PDFs") a
  // frame pointing at the PDF downloads it under the blob's GUID instead. Older browsers lack the flag: assume yes.
  return navigator.pdfViewerEnabled !== false;
}

export function dispose() {
  while (cleanups.length) cleanups.pop()();
  dotnet = null;
  dragDepth = 0;
  setDragging(false);
  clearOutput();
  if (fileUrl) URL.revokeObjectURL(fileUrl);
  fileUrl = null;
  pending = new Uint8Array(0);
  delete document.documentElement.dataset.base64Ready;
}

function listen(target, type, handler) {
  target.addEventListener(type, handler);
  cleanups.push(() => target.removeEventListener(type, handler));
}

// ---------- files ----------

export function openFile() {
  const input = document.createElement('input');
  input.type = 'file'; // no `accept`: any file type
  input.addEventListener('change', () => {
    if (input.files?.[0]) loadFile(input.files[0], 'opened');
  });
  input.click();
}

async function loadFile(file, how) {
  if (!dotnet) return;
  if (file.size > maxBytes) {
    await dotnet.invokeMethodAsync('OnFileRejected', file.name, file.size);
    return;
  }

  pending = new Uint8Array(await file.arrayBuffer());
  if (fileUrl) URL.revokeObjectURL(fileUrl);
  // SVG is left out: it is shown as a file, and never rendered from an untrusted upload here.
  fileUrl = /^image\/(png|jpeg|gif|webp|bmp|avif)$/.test(file.type) ? URL.createObjectURL(file) : null;
  await dotnet.invokeMethodAsync('OnFileLoaded', file.name, file.size, file.type || '', fileUrl, how);
}

/** The bytes waiting for .NET (file or clipboard text as UTF-8); .NET reads them as a stream. Cleared after reading. */
export function takeBytes() {
  const bytes = pending;
  pending = new Uint8Array(0);
  return bytes;
}

// ---------- decoded output ----------

/**
 * Receives the decoded bytes from .NET (a DotNetStreamReference) and keeps them as a Blob.
 * Returns an object URL for <img> / <iframe>, or null when a newer call replaced this one meanwhile.
 */
export async function setOutput(streamRef, mimeType) {
  const version = ++outputVersion;
  const buffer = await streamRef.arrayBuffer();
  if (version !== outputVersion) return null;
  clearOutput();
  outputVersion = version;
  const blob = new Blob([buffer], { type: mimeType || 'application/octet-stream' });
  output = { blob, url: URL.createObjectURL(blob) };
  return output.url;
}

export function clearOutput() {
  outputVersion++;
  if (output) {
    const url = output.url;
    // A download started from this URL may still be reading it.
    setTimeout(() => URL.revokeObjectURL(url), 10_000);
  }
  output = null;
}

/**
 * Saves the decoded bytes as `name`. With `preferPicker` (the desktop window) and the File System Access API
 * available (WebView2, Chromium), a save dialog asks where; otherwise the browser downloads the file as usual.
 * Returns 'saved', 'downloaded', 'cancelled' or 'none' (nothing to save).
 */
export async function download(name, preferPicker) {
  if (!output) return 'none';
  if (preferPicker && typeof window.showSaveFilePicker === 'function') {
    try {
      const handle = await window.showSaveFilePicker({ suggestedName: name });
      const writable = await handle.createWritable();
      await writable.write(output.blob);
      await writable.close();
      return 'saved';
    } catch (e) {
      if (e?.name === 'AbortError') return 'cancelled';
      // Not allowed here (permissions, sandbox): fall back to a plain download.
    }
  }

  const a = document.createElement('a');
  a.href = output.url;
  a.download = name;
  document.body.appendChild(a);
  a.click();
  a.remove();
  return 'downloaded';
}

/** Puts the decoded image on the clipboard. Browsers only accept PNG there, so other formats are redrawn as PNG. */
export async function copyImage() {
  if (!output || !navigator.clipboard?.write || typeof ClipboardItem === 'undefined') return false;
  try {
    const png = output.blob.type === 'image/png' ? output.blob : await toPng(output.url);
    await navigator.clipboard.write([new ClipboardItem({ 'image/png': png })]);
    return true;
  } catch {
    return false;
  }
}

async function toPng(url) {
  const image = new Image();
  image.src = url;
  await image.decode();
  const canvas = document.createElement('canvas');
  canvas.width = image.naturalWidth || 512;   // an SVG without a size has no natural size
  canvas.height = image.naturalHeight || 512;
  canvas.getContext('2d').drawImage(image, 0, 0, canvas.width, canvas.height);
  return await new Promise((resolve, reject) => canvas.toBlob(b => (b ? resolve(b) : reject(new Error('toBlob failed'))), 'image/png'));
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
  if (file) loadFile(file, 'dropped');
}

function setDragging(on) {
  document.querySelector('.b64-page')?.classList.toggle('is-dragging', on);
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

// Dragging .b64-divider sets the input pane's width (a CSS variable on .b64-split). Double-click resets it to half.
function onDividerDown(e) {
  const divider = e.target.closest?.('.b64-divider');
  if (!divider || e.button !== 0) return;
  const split = divider.closest('.b64-split');
  if (!split) return;
  e.preventDefault();
  divider.setPointerCapture(e.pointerId);
  const rect = split.getBoundingClientRect();
  const move = (ev) => {
    const width = Math.min(Math.max(ev.clientX - rect.left, 260), rect.width - 260);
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
  const split = e.target.closest?.('.b64-divider')?.closest('.b64-split');
  split?.style.removeProperty('--input-w');
}
