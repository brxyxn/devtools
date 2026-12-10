// Browser half of the Mermaid Editor (Tools/Mermaid). MermaidInterop.cs imports this module, which Vite bundles with
// mermaid.js 11 and jsPDF into wwwroot/dist/mermaid-interop.js — everything is local, so the desktop app works offline.
//
// What lives here, and why not in .NET:
// - rendering: mermaid.parse() then mermaid.render() need a DOM to measure text;
// - pan and zoom: a CSS transform on the stage, changed on every wheel or pointer event (60 fps, no round trip);
// - export and copy: <canvas>, Blob, the clipboard and the save dialog are browser APIs;
// - files: the picker, drag-and-drop anywhere on the page, and the clipboard text.
// .NET owns everything else (the source, the saved diagrams, what the page shows) and calls in here.
//
// Text going to .NET can be large while one SignalR message from the browser is capped at 32 KB, so file and
// clipboard text is held here and pulled as a stream (takeText), as in the other tools.

import mermaid from 'mermaid';
import { jsPDF } from 'jspdf';

const MIN_ZOOM = 0.1;
const MAX_ZOOM = 8;
const PAN_STEP = 40;
const PAD_X = 24;
const PAD_Y = 40;
const MAX_CANVAS = 16384;
const FILE_EXTENSIONS = ['.mmd', '.mermaid', '.md', '.markdown', '.txt'];

let dotnet = null;
let maxBytes = 1024 * 1024;
let pending = new Uint8Array(0);
const cleanups = [];
const canvasCleanups = [];
let renderSeq = 0;
let queue = Promise.resolve();

// The last diagram that rendered: kept while the source has a parse error ("Showing previous preview").
const good = { svg: null, source: null, theme: 'match', width: 0, height: 0 };
// Pan and zoom of the preview: translate (x, y) from the canvas centre, then scale z.
const view = { x: 0, y: 0, z: 1 };
let zoomReport = 0;

// ---------- lifecycle ----------

export function init(callbacks, options) {
  dispose();
  dotnet = callbacks;
  maxBytes = options?.maxBytes ?? maxBytes;
  // Capture phase: Monaco would otherwise take a file dropped on the editor and insert its name or text itself.
  listen(document, 'dragover', onDragOver, true);
  listen(document, 'drop', onDrop, true);
  listen(document, 'keydown', onPlusKey, false);
  listen(window, 'resize', onResize, false);
  // "Match app" follows the app theme: re-render the last good diagram with the other theme's colours.
  const observer = new MutationObserver(() => {
    if (good.theme === 'match' && good.source) rerenderGood();
  });
  observer.observe(document.documentElement, { attributes: true, attributeFilter: ['data-theme'] });
  cleanups.push(() => observer.disconnect());
  document.documentElement.dataset.mermaidReady = 'true';
  return isNarrow();
}

export function dispose() {
  while (cleanups.length) cleanups.pop()();
  detachCanvas();
  dotnet = null;
  delete document.documentElement.dataset.mermaidReady;
}

function listen(target, type, handler, options) {
  target.addEventListener(type, handler, options);
  cleanups.push(() => target.removeEventListener(type, handler, options));
}

export function isNarrow() {
  return window.matchMedia('(max-width: 860px)').matches;
}

export function focus(selector) {
  const el = document.querySelector(selector);
  el?.focus();
  if (el instanceof HTMLInputElement) el.select();
}

// ---------- rendering ----------

/** Mermaid's settings for a theme id ("match", "default", "forest", "neutral", "dark"); "match" reads the app's tokens. */
function configFor(theme, appTheme) {
  const base = {
    startOnLoad: false,
    securityLevel: 'strict',
    maxTextSize: 200000,
    maxEdges: 2000,
    // SVG <text> labels instead of HTML in <foreignObject>: a canvas refuses to export an SVG with foreignObject
    // (it would be "tainted"), so PNG, PDF and copy-image need this; the preview uses it too so exports match it.
    htmlLabels: false,
    suppressErrorRendering: true,
    // Flowchart edges as straight runs with rounded corners, and labels sitting on them, as most Mermaid renderers
    // now draw them (the "basis" default bends every edge into a long S-curve).
    flowchart: { curve: 'rounded' },
  };
  // Mermaid's own themes keep Mermaid's own font, so a diagram looks the same here as in other Mermaid renderers
  // (mermaid.live, GitHub, docs sites) when it is shared. Only "Match app" takes the app's font.
  if (theme !== 'match') return { ...base, theme };
  return {
    ...base,
    fontFamily: 'Inter, "Segoe UI", system-ui, -apple-system, Helvetica, Arial, sans-serif',
    theme: 'base',
    themeVariables: matchVariables(appTheme ?? currentAppTheme()),
  };
}

function currentAppTheme() {
  return document.documentElement.dataset.theme === 'light' ? 'light' : 'dark';
}

// The app's design tokens (tokens.css) for one theme, read from a hidden probe element with data-theme set: custom
// properties under [data-theme="light"] apply to any element with that attribute, not only <html>.
function matchVariables(appTheme) {
  const probe = document.createElement('div');
  probe.dataset.theme = appTheme;
  probe.hidden = true;
  document.body.appendChild(probe);
  const style = getComputedStyle(probe);
  const t = (name) => toHex(style.getPropertyValue(name).trim());
  const vars = {
    darkMode: appTheme === 'dark',
    background: t('--bg-inset'),
    fontFamily: style.getPropertyValue('--font-sans').trim() || undefined,
    fontSize: '14px',
    primaryColor: t('--bg-raised'),
    primaryTextColor: t('--fg'),
    primaryBorderColor: t('--accent'),
    secondaryColor: t('--accent-soft'),
    secondaryTextColor: t('--fg'),
    secondaryBorderColor: t('--accent'),
    tertiaryColor: t('--bg-hover'),
    tertiaryTextColor: t('--fg'),
    tertiaryBorderColor: t('--border-strong'),
    lineColor: t('--fg-muted'),
    textColor: t('--fg'),
    mainBkg: t('--bg-raised'),
    nodeBorder: t('--accent'),
    clusterBkg: t('--bg-panel'),
    clusterBorder: t('--border-strong'),
    edgeLabelBackground: t('--bg-inset'),
    titleColor: t('--fg'),
    noteBkgColor: t('--warn-soft'),
    noteTextColor: t('--fg'),
    noteBorderColor: t('--warn'),
    actorBkg: t('--bg-raised'),
    actorBorder: t('--accent'),
    actorTextColor: t('--fg'),
    signalColor: t('--fg-muted'),
    signalTextColor: t('--fg'),
    labelBoxBkgColor: t('--bg-raised'),
    labelTextColor: t('--fg'),
    errorBkgColor: t('--err-soft'),
    errorTextColor: t('--err'),
  };
  probe.remove();
  return vars;
}

// Any CSS colour → "#rrggbb" (mermaid's colour maths only understands hex, rgb() and hsl()). Translucent token colours
// are flattened onto the theme's surface so they stay readable as fills.
let colorContext = null;
function toHex(color) {
  colorContext ??= document.createElement('canvas').getContext('2d');
  colorContext.fillStyle = '#000000';
  colorContext.fillStyle = color || '#000000';
  const value = colorContext.fillStyle;
  if (value.startsWith('#')) return value;
  const [r, g, b, a = 1] = value.match(/[\d.]+/g).map(Number);
  const surface = currentAppTheme() === 'light' ? 255 : 30;
  const mix = (c) => Math.round(c * a + surface * (1 - a)).toString(16).padStart(2, '0');
  return `#${mix(r)}${mix(g)}${mix(b)}`;
}

// mermaid keeps one global configuration, so renders must not interleave: each waits for the previous one.
function serial(task) {
  const run = queue.then(task, task);
  queue = run.catch(() => {});
  return run;
}

/** Renders `source` off-screen with a theme; resolves to { svg, width, height } or throws mermaid's error. */
async function renderSvg(source, theme, appTheme) {
  mermaid.initialize(configFor(theme, appTheme));
  const id = `mm-svg-${++renderSeq}`;
  try {
    await mermaid.parse(source);
    const { svg } = await mermaid.render(id, source);
    return normalise(solidEdgeLabels(svg));
  } finally {
    // A failed render can leave its scratch element behind.
    document.getElementById(`d${id}`)?.remove();
    document.getElementById(id)?.remove();
  }
}

// Edge labels ("Yes", "No") on a solid box, as other Mermaid renderers show them. mermaid's themes give the box a
// translucent colour (default: rgba(232,232,232, 0.8)) and, with SVG labels, also opacity .5, so the edge line shows
// through the label. Other renderers paint the same colour fully opaque (#e8e8e8 for Default, measured on the user's
// reference image), so each rgba() in the .edgeLabel rules loses its alpha and the opacity goes to 1.
function solidEdgeLabels(svgText) {
  const hex = (_, r, g, b) => '#' + [r, g, b].map((c) => Math.round(Number(c)).toString(16).padStart(2, '0')).join('');
  return svgText.replace(/<style>([\s\S]*?)<\/style>/, (_, css) => {
    const solid = css.replace(/[^{}]*\.edgeLabel[^{}]*\{[^}]*\}/g, (rule) => rule
      .replace(/rgba\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*[\d.]+\s*\)/g, hex)
      .replace(/(^|[;{])\s*opacity\s*:\s*[\d.]+/g, '$1opacity:1'));
    return `<style>${solid}</style>`;
  });
}

// Gives the SVG fixed width/height from its viewBox (mermaid sets width="100%" and a max-width style), so the stage
// has a real size to pan and zoom, and exports know their pixel size.
function normalise(svgText) {
  const doc = new DOMParser().parseFromString(svgText, 'image/svg+xml');
  const svg = doc.documentElement;
  const box = (svg.getAttribute('viewBox') ?? '').split(/[\s,]+/).map(Number);
  const width = Math.max(1, Math.ceil(box[2] || parseFloat(svg.getAttribute('width')) || 300));
  const height = Math.max(1, Math.ceil(box[3] || parseFloat(svg.getAttribute('height')) || 150));
  svg.setAttribute('width', String(width));
  svg.setAttribute('height', String(height));
  svg.style.removeProperty('max-width');
  return { svg: new XMLSerializer().serializeToString(svg), width, height };
}

/**
 * Renders the editor's source into the preview. Returns { ok, ms, width, height } or { ok: false, error: { message,
 * line, column } } — then the previous diagram stays on screen (.NET dims it). Positions are 1-based.
 */
export function render(source, theme) {
  return serial(async () => {
    const started = performance.now();
    try {
      const result = await renderSvg(source, theme);
      Object.assign(good, { svg: result.svg, source, theme, width: result.width, height: result.height });
      showGood();
      return { ok: true, ms: performance.now() - started, width: result.width, height: result.height };
    } catch (e) {
      return { ok: false, ms: performance.now() - started, error: describeError(e) };
    }
  });
}

// mermaid's two parser families report positions differently (see MermaidErrors.cs): Jison errors carry hash.loc
// (first_line 1-based, first_column 0-based) or hash.line (0-based); Langium-based ones put line/column on the error
// or in the message ("… at line 2, column 5").
function describeError(e) {
  const message = String(e?.message ?? e?.str ?? e ?? 'Unknown error');
  const hash = e?.hash;
  let line = null;
  let column = null;
  if (hash?.loc && Number.isFinite(hash.loc.first_line)) {
    line = hash.loc.first_line;
    column = Number.isFinite(hash.loc.first_column) ? hash.loc.first_column + 1 : null;
  } else if (hash && Number.isFinite(hash.line)) {
    line = hash.line + 1;
  } else if (Number.isFinite(e?.line)) {
    line = e.line;
    column = Number.isFinite(e?.column) ? e.column : null;
  } else {
    const m = /line[:\s]+(\d+)(?:,?\s*column[:\s]+(\d+))?/i.exec(message);
    if (m) {
      line = Number(m[1]);
      column = m[2] ? Number(m[2]) : null;
    }
  }
  return { message, line, column };
}

async function rerenderGood() {
  const source = good.source;
  await serial(async () => {
    try {
      const result = await renderSvg(source, good.theme);
      if (good.source === source) {
        Object.assign(good, { svg: result.svg, width: result.width, height: result.height });
        showGood();
      }
    } catch {
      // It rendered before; a theme change does not break it.
    }
  });
}

function showGood() {
  const stage = document.getElementById('mm-stage');
  if (!stage || !good.svg) return;
  stage.innerHTML = good.svg;
  paintCanvas(good.theme);
  applyView();
}

// The preview pane takes the diagram's own background (the one exports use): white behind Mermaid's light themes,
// so the default theme looks as it does everywhere else even while the app is dark. The CSS grid dots stay on top.
function paintCanvas(theme) {
  const canvas = document.getElementById('mm-canvas');
  if (canvas) canvas.style.backgroundColor = theme ? backgroundFor(theme, currentAppTheme()) : '';
}

/** Forgets the last diagram (another diagram was opened, or the editor was cleared). */
export function clear() {
  Object.assign(good, { svg: null, source: null, width: 0, height: 0 });
  const stage = document.getElementById('mm-stage');
  if (stage) stage.innerHTML = '';
  paintCanvas(null);
}

/** The rendered size, for the export dialog's Scale labels. */
export function size() {
  return { width: good.width, height: good.height };
}

// ---------- pan and zoom ----------

/** Wires the preview canvas (call after it is rendered); puts the last diagram back on a freshly drawn stage. */
export function attachCanvas() {
  detachCanvas();
  const canvas = document.getElementById('mm-canvas');
  if (!canvas) return;
  const on = (target, type, handler, options) => {
    target.addEventListener(type, handler, options);
    canvasCleanups.push(() => target.removeEventListener(type, handler, options));
  };

  // Non-passive, so preventDefault stops the page from scrolling, and Ctrl+wheel from zooming the whole page.
  on(canvas, 'wheel', (e) => {
    e.preventDefault();
    if (e.ctrlKey || e.metaKey) {
      // One mouse notch (deltaY ≈ 100) zooms ×1.1; a trackpad pinch (ctrlKey + small deltas) zooms smoothly.
      const notches = e.deltaMode === 1 ? e.deltaY / 3 : e.deltaY / 100;
      zoomAt(Math.pow(1.1, -notches), e.clientX, e.clientY);
    } else {
      view.x -= e.deltaX;
      view.y -= e.deltaY;
      applyView();
    }
  }, { passive: false });

  let drag = null;
  on(canvas, 'pointerdown', (e) => {
    if (e.button !== 0 || e.target.closest('.zoombar, .canvas-badge, button')) return;
    drag = { id: e.pointerId, sx: e.clientX - view.x, sy: e.clientY - view.y };
    canvas.setPointerCapture(e.pointerId);
    canvas.classList.add('is-grabbing');
  });
  on(canvas, 'pointermove', (e) => {
    if (!drag || e.pointerId !== drag.id) return;
    view.x = e.clientX - drag.sx;
    view.y = e.clientY - drag.sy;
    applyView();
  });
  const end = () => {
    drag = null;
    canvas.classList.remove('is-grabbing');
  };
  on(canvas, 'pointerup', end);
  on(canvas, 'pointercancel', end);

  on(canvas, 'keydown', (e) => {
    const step = { ArrowLeft: [PAN_STEP, 0], ArrowRight: [-PAN_STEP, 0], ArrowUp: [0, PAN_STEP], ArrowDown: [0, -PAN_STEP] }[e.key];
    if (!step || e.ctrlKey || e.metaKey || e.altKey) return;
    e.preventDefault();
    view.x += step[0];
    view.y += step[1];
    applyView();
  });

  showGood();
}

function detachCanvas() {
  while (canvasCleanups.length) canvasCleanups.pop()();
}

function applyView() {
  const stage = document.getElementById('mm-stage');
  if (!stage) return;
  stage.style.transform = `translate(${view.x - (good.width * view.z) / 2}px, ${view.y - (good.height * view.z) / 2}px) scale(${view.z})`;
  reportZoom();
}

// .NET shows "Zoom 100%" in the zoom bar and status bar; a wheel sends many events, so report at most every 100 ms.
function reportZoom() {
  if (zoomReport) return;
  zoomReport = setTimeout(() => {
    zoomReport = 0;
    dotnet?.invokeMethodAsync('OnZoom', view.z);
  }, 100);
}

const clampZoom = (z) => Math.min(MAX_ZOOM, Math.max(MIN_ZOOM, z));

/** Zooms by a factor around a point on screen (the canvas centre when no point is given). */
function zoomAt(factor, clientX, clientY) {
  const canvas = document.getElementById('mm-canvas');
  if (!canvas) return;
  const box = canvas.getBoundingClientRect();
  const cx = (clientX ?? box.left + box.width / 2) - (box.left + box.width / 2);
  const cy = (clientY ?? box.top + box.height / 2) - (box.top + box.height / 2);
  const z = clampZoom(view.z * factor);
  // Keep the diagram point under the cursor where it is.
  view.x = cx - ((cx - view.x) * z) / view.z;
  view.y = cy - ((cy - view.y) * z) / view.z;
  view.z = z;
  applyView();
}

export function zoomBy(factor) {
  zoomAt(factor);
}

/** 100 %, centred. */
export function zoomReset() {
  Object.assign(view, { x: 0, y: 0, z: 1 });
  applyView();
}

/** The whole diagram in view: 24 px either side, 40 px top and bottom. */
export function fit() {
  const canvas = document.getElementById('mm-canvas');
  if (!canvas || !canvas.clientWidth || !good.width) {
    zoomReset();
    return;
  }
  const z = Math.min((canvas.clientWidth - 2 * PAD_X) / good.width, (canvas.clientHeight - 2 * PAD_Y) / good.height);
  Object.assign(view, { x: 0, y: 0, z: clampZoom(z) });
  applyView();
}

// "+" (Shift+= on most layouts, or the keypad) zooms in like "=", outside text fields. The shell binds "=" itself.
function onPlusKey(e) {
  if (e.key !== '+' || e.ctrlKey || e.metaKey || e.altKey) return;
  const t = e.composedPath()[0];
  if (t instanceof HTMLElement && (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName) || t.getAttribute('role') === 'combobox')) return;
  if (!document.getElementById('mm-canvas') || document.querySelector('.overlay')) return;
  e.preventDefault();
  zoomAt(1.25);
}

let resizeTimer = 0;
function onResize() {
  clearTimeout(resizeTimer);
  resizeTimer = setTimeout(fit, 150);
}

// ---------- the split ----------

/** Lets the divider be dragged; reports the new source width in percent to .NET when the drag ends. */
export function attachDivider(min, max) {
  const divider = document.getElementById('mm-divider');
  const split = document.getElementById('mm-split');
  const source = document.getElementById('mm-pane-source');
  if (!divider || !split || !source || divider.dataset.wired) return;
  divider.dataset.wired = 'true';
  let sizing = null;
  const percentAt = (x) => {
    const box = split.getBoundingClientRect();
    return Math.max(min, Math.min(max, ((x - box.left) / box.width) * 100));
  };
  divider.addEventListener('pointerdown', (e) => {
    if (e.button !== 0) return;
    sizing = e.pointerId;
    divider.setPointerCapture(e.pointerId);
    split.classList.add('is-dragging');
    e.preventDefault();
  });
  divider.addEventListener('pointermove', (e) => {
    if (sizing !== e.pointerId) return;
    source.style.flexBasis = `${percentAt(e.clientX).toFixed(1)}%`;
  });
  const end = (e) => {
    if (sizing !== e.pointerId) return;
    sizing = null;
    split.classList.remove('is-dragging');
    dotnet?.invokeMethodAsync('OnSplit', percentAt(e.clientX));
  };
  divider.addEventListener('pointerup', end);
  divider.addEventListener('pointercancel', end);
}

// ---------- export and copy ----------

const LIGHT = 'light';
const DARK = 'dark';

// The theme a file is drawn with: as previewed, or forced light or dark ("match" then uses that app theme's tokens).
function exportTheme(previewTheme, force) {
  if (force === LIGHT) return previewTheme === 'dark' ? { theme: 'default' } : { theme: previewTheme, appTheme: LIGHT };
  if (force === DARK) return previewTheme === 'match' ? { theme: 'match', appTheme: DARK } : { theme: 'dark' };
  return { theme: previewTheme, appTheme: currentAppTheme() };
}

function backgroundFor(theme, appTheme) {
  if (theme === 'match') {
    const probe = document.createElement('div');
    probe.dataset.theme = appTheme;
    probe.hidden = true;
    document.body.appendChild(probe);
    const color = toHex(getComputedStyle(probe).getPropertyValue('--bg-inset').trim());
    probe.remove();
    return color;
  }
  return theme === 'dark' ? '#333333' : '#ffffff';
}

/** The SVG for an export: re-rendered when the theme differs from the preview's, with a background unless transparent. */
async function exportSvg(options) {
  if (!good.source) throw new Error('Nothing rendered yet');
  const { theme, appTheme } = exportTheme(good.theme, options.theme);
  const sameAsPreview = theme === good.theme && (theme !== 'match' || appTheme === currentAppTheme());
  const rendered = sameAsPreview ? { svg: good.svg, width: good.width, height: good.height } : await serial(() => renderSvg(good.source, theme, appTheme));
  let svg = rendered.svg;
  if (!options.transparent) {
    const fill = backgroundFor(theme, appTheme ?? currentAppTheme());
    svg = svg.replace(/^<svg\b([^>]*)>/, (m, attrs) => {
      const box = /viewBox="([^"]+)"/.exec(attrs)?.[1].split(/[\s,]+/) ?? ['0', '0', rendered.width, rendered.height];
      return `${m}<rect x="${box[0]}" y="${box[1]}" width="${box[2]}" height="${box[3]}" fill="${fill}"/>`;
    });
  }
  return { svg: '<?xml version="1.0" encoding="UTF-8"?>\n' + svg, width: rendered.width, height: rendered.height };
}

async function svgToPng(svg, width, height, scale) {
  let s = scale;
  if (width * s > MAX_CANVAS || height * s > MAX_CANVAS) s = Math.min(MAX_CANVAS / width, MAX_CANVAS / height);
  const w = Math.round(width * s);
  const h = Math.round(height * s);
  const url = URL.createObjectURL(new Blob([svg], { type: 'image/svg+xml' }));
  try {
    const image = new Image();
    image.src = url;
    await image.decode();
    const canvas = document.createElement('canvas');
    canvas.width = w;
    canvas.height = h;
    canvas.getContext('2d').drawImage(image, 0, 0, w, h);
    const blob = await new Promise((resolve, reject) => canvas.toBlob((b) => (b ? resolve(b) : reject(new Error('PNG failed'))), 'image/png'));
    return { blob, width: w, height: h, reduced: s < scale ? s : null };
  } finally {
    URL.revokeObjectURL(url);
  }
}

/** Builds the file for the export options; { blob, width, height, reduced }. */
async function build(options) {
  const { svg, width, height } = await exportSvg(options);
  if (options.format === 'svg') return { blob: new Blob([svg], { type: 'image/svg+xml' }), width, height, reduced: null };
  if (options.format === 'png') return svgToPng(svg, width, height, options.scale);
  // PDF: one page the size of the diagram (1 px = 1 pt), with the diagram drawn at 2x for sharp print.
  const png = await svgToPng(svg, width, height, 2);
  const pdf = new jsPDF({ orientation: width >= height ? 'landscape' : 'portrait', unit: 'pt', format: [width, height], compress: true });
  pdf.addImage(new Uint8Array(await png.blob.arrayBuffer()), 'PNG', 0, 0, width, height);
  return { blob: pdf.output('blob'), width, height, reduced: null };
}

/**
 * Exports to a file. options: { format: 'svg'|'png'|'pdf', scale, transparent, theme: 'as'|'light'|'dark', fileName,
 * preferPicker }. Returns { outcome: 'saved'|'downloaded'|'cancelled'|'failed', width, height, reduced, message }.
 */
export async function exportFile(options) {
  try {
    const file = await build(options);
    const outcome = await save(file.blob, options.fileName, options.preferPicker);
    return { outcome, width: file.width, height: file.height, reduced: file.reduced };
  } catch (e) {
    return { outcome: 'failed', message: String(e?.message ?? e) };
  }
}

// Saves a blob. In the desktop window (preferPicker) the File System Access API shows a save dialog where it exists
// (WebView2); elsewhere, and if it is refused, the browser downloads the file as usual.
async function save(blob, name, preferPicker) {
  if (preferPicker && typeof window.showSaveFilePicker === 'function') {
    try {
      const handle = await window.showSaveFilePicker({ suggestedName: name });
      const writable = await handle.createWritable();
      await writable.write(blob);
      await writable.close();
      return 'saved';
    } catch (e) {
      if (e?.name === 'AbortError') return 'cancelled';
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

/** Copies the diagram as PNG (1x or the given scale). False where the webview cannot put images on the clipboard. */
export async function copyPng(options) {
  if (!navigator.clipboard?.write || typeof ClipboardItem === 'undefined' || !good.source) return false;
  try {
    // A promise inside the ClipboardItem keeps the user's click "active" while the PNG is drawn (Safari needs it).
    const png = build({ ...options, format: 'png' }).then((f) => f.blob);
    await navigator.clipboard.write([new ClipboardItem({ 'image/png': png })]);
    return true;
  } catch {
    return false;
  }
}

/** Copies the SVG markup; returns its size in bytes, or -1 when the clipboard refused. */
export async function copySvg(options) {
  if (!good.source) return -1;
  const { svg } = await exportSvg({ ...options, format: 'svg' });
  return (await copyText(svg)) ? new TextEncoder().encode(svg).length : -1;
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

/** Draws the export dialog's live preview into #mm-export-preview with the dialog's theme and background. */
export async function showExportPreview(options) {
  const host = document.getElementById('mm-export-preview');
  if (!host || !good.source) return;
  try {
    const { svg } = await exportSvg({ ...options, format: 'svg' });
    if (document.getElementById('mm-export-preview') === host) host.innerHTML = svg.replace(/^<\?xml[^>]*>\s*/, '');
  } catch {
    host.textContent = '';
  }
}

// ---------- files and clipboard text ----------

export function openFile() {
  const input = document.createElement('input');
  input.type = 'file';
  input.accept = FILE_EXTENSIONS.join(',');
  input.addEventListener('change', () => {
    if (input.files?.[0]) loadFile(input.files[0]);
  });
  input.click();
}

async function loadFile(file) {
  if (!dotnet) return;
  const name = file.name.toLowerCase();
  if (!FILE_EXTENSIONS.some((ext) => name.endsWith(ext))) {
    await dotnet.invokeMethodAsync('OnFileRejected', `Not a Mermaid or Markdown file: ${file.name}. Open a .mmd, .mermaid, .md or .txt file.`);
    return;
  }
  if (file.size > maxBytes) {
    await dotnet.invokeMethodAsync('OnFileRejected', `File too large (${(file.size / 1048576).toFixed(1)} MB). The limit is ${Math.round(maxBytes / 1048576)} MB.`);
    return;
  }
  const bytes = new Uint8Array(await file.arrayBuffer());
  const bom = bytes.length >= 3 && bytes[0] === 0xef && bytes[1] === 0xbb && bytes[2] === 0xbf;
  const body = bom ? bytes.subarray(3) : bytes;
  try {
    new TextDecoder('utf-8', { fatal: true }).decode(body);
  } catch {
    await dotnet.invokeMethodAsync('OnFileRejected', `Not a text file: ${file.name}`);
    return;
  }
  pending = body;
  await dotnet.invokeMethodAsync('OnFileLoaded', file.name, file.size);
}

/** The text waiting for .NET (a file or the clipboard); .NET reads it as a stream. Cleared after reading. */
export function takeText() {
  const bytes = pending;
  pending = new Uint8Array(0);
  return bytes;
}

/** Reads the clipboard into the held text. False when the browser blocks it (permission, or not a secure context). */
export async function readClipboard() {
  try {
    if (!navigator.clipboard?.readText) return false;
    pending = new TextEncoder().encode(await navigator.clipboard.readText());
    return true;
  } catch {
    return false;
  }
}

const hasFiles = (e) => Array.from(e.dataTransfer?.types ?? []).includes('Files');
const onPage = () => document.querySelector('.mm-page') !== null;

function onDragOver(e) {
  if (!hasFiles(e) || !onPage()) return;
  e.preventDefault(); // allows the drop
  e.stopPropagation();
  e.dataTransfer.dropEffect = 'copy';
}

async function onDrop(e) {
  if (!hasFiles(e) || !onPage()) return;
  e.preventDefault(); // the browser would otherwise open the file instead of the app
  e.stopPropagation(); // and Monaco would insert it
  const file = e.dataTransfer.files?.[0];
  if (file) await loadFile(file);
}
