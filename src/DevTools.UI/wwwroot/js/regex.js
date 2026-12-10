// Browser half of the Regex Checker page (Tools/RegexChecker). RegexInterop.cs imports this module.
// It reads test-text files (picker, or drag-and-drop anywhere on the page with the test-text editor highlighted),
// reads and writes the clipboard, and focuses elements by id. Text going to .NET is kept here and pulled as a stream
// (takeText), because one SignalR message from the browser is capped at 32 KB.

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
  document.documentElement.dataset.regexReady = 'true';
}

export function dispose() {
  while (cleanups.length) cleanups.pop()();
  dotnet = null;
  dragDepth = 0;
  setDragging(false);
  delete document.documentElement.dataset.regexReady;
}

function listen(target, type, handler) {
  target.addEventListener(type, handler);
  cleanups.push(() => target.removeEventListener(type, handler));
}

// ---------- files ----------

export function openFile() {
  const input = document.createElement('input');
  input.type = 'file';
  input.accept = '.txt,.log,.csv,.json,.xml,.md,.cs,.go,.ts,.js,.sql,.yaml,.yml,text/*';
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
    await dotnet.invokeMethodAsync('OnFileRejected', `${file.name} doesn't look like text`);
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

/** The bytes waiting for .NET (file or clipboard); .NET reads them as a stream. Cleared after reading. */
export function takeText() {
  const bytes = pending;
  pending = new Uint8Array(0);
  return bytes;
}

// ---------- drag and drop ----------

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
  document.querySelector('.rx-page')?.classList.toggle('is-dragging', on);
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

// ---------- focus and scrolling ----------

/** Focuses the element with `id` (the Timeout select), if it is on the page. */
export function focusId(id) {
  document.getElementById(id)?.focus();
}

/** Scrolls the selected row of the matches table into view (the table is virtualised; the row may not exist yet). */
export function scrollRowIntoView(index, rowHeight) {
  const scroller = document.getElementById('rx-matches-scroll');
  if (!scroller) return;
  const row = scroller.querySelector(`tr[data-index="${index}"]`);
  if (row) {
    row.scrollIntoView({ block: 'nearest' });
    return;
  }
  // Not rendered yet (virtualised): rows have a fixed height, so the offset is known.
  const top = index * rowHeight;
  const head = scroller.querySelector('thead')?.offsetHeight ?? 0;
  if (top < scroller.scrollTop) scroller.scrollTop = top;
  else if (top + rowHeight + head > scroller.scrollTop + scroller.clientHeight) scroller.scrollTop = top + rowHeight + head - scroller.clientHeight;
}
