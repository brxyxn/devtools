// Browser half of the Daily Tracker: microphone capture (hold to talk), the waveform, the input level meter,
// Enter-to-send in the Assistant's composer, "G then T", Esc to stop a reply (v1.11.0) and for the Assistant drawer, clipboard writes, and keeping
// the Assistant panel at the newest message. Loaded by TrackerInterop.cs.
//
// Audio: an AudioWorklet taps the microphone; the AudioContext asks for 16 kHz (Whisper's rate) and the samples
// are resampled linearly if the browser ignores that (spike 3). The finished recording stays here until .NET asks
// for it with takeAudio(), which returns the raw float32 bytes as a stream: nothing is uploaded anywhere.

const MAX_SECONDS = 120;
const RATE = 16000;
// Same breakpoint as tracker.css: at and below it the Assistant is a drawer.
const NARROW = '(max-width: 860px)';

let dotnet = null;
let rec = null;          // the recording in progress: { stream, ctx, node, analyser, chunks, started, timer, raf }
let state = 'idle';      // idle | starting | recording
let stopRequested = false;
let cancelRequested = false;
// Esc pressed while .NET already shows the recording but startRecording() has not reached this module yet (the
// render and the interop call travel separately). The recording that starts next is cancelled right away.
let cancelRequestedAt = 0;
let endedAt = 0;
let finished = null;     // Float32Array of the last recording, until takeAudio()
let gPressedAt = 0;
// v1.15.0: when "G then T" last showed Today. T alone is "Edit time" (a shell shortcut, handled before this module
// sees the key), so .NET asks wasGoToToday() and skips Edit time for the T of G-then-T.
let goToTodayAt = 0;
let meter = null;
// The last recording steps and keys, oldest first: read by the browser tests through debugState() to explain a
// recording that ended on its own (v1.15.1). A few dozen short strings; nothing leaves the page.
const trace = [];
function note(what) {
  trace.push(`${Math.round(performance.now())} ${what} [${state}]`);
  if (trace.length > 40) trace.shift();
}

const workletSource = `
  class Tap extends AudioWorkletProcessor {
    process(inputs) {
      const ch = inputs[0][0];
      if (ch) this.port.postMessage(ch.slice(0));
      return true;
    }
  }
  registerProcessor('devtools-tap', Tap);`;

export function init(callbacks) {
  note('init');
  dotnet = callbacks;
  window.addEventListener('keydown', onKeyDown, true);
  window.addEventListener('keyup', onKeyUp, true);
  window.addEventListener('pointerup', onPointerUp, true);
  document.addEventListener('keydown', onCaptureKeyDown);
  followRail();
  // Set once the tracker's keys work (Enter to send, Alt+M); end-to-end tests wait for it.
  document.documentElement.dataset.trackerReady = 'true';
}

export function dispose() {
  note('dispose');
  window.removeEventListener('keydown', onKeyDown, true);
  window.removeEventListener('keyup', onKeyUp, true);
  window.removeEventListener('pointerup', onPointerUp, true);
  document.removeEventListener('keydown', onCaptureKeyDown);
  delete document.documentElement.dataset.trackerReady;
  unfollowRail();
  cancelRecording();
  stopLevelMeter();
  dotnet = null;
}

// ---- recording ----------------------------------------------------------------------------------------------

// Starts recording from the chosen microphone (deviceId, or '' for the default). Returns the microphone's name,
// or throws with a readable message (permission denied, no microphone).
export async function startRecording(deviceId) {
  note('startRecording');
  if (state !== 'idle') return rec?.label ?? '';
  state = 'starting';
  stopRequested = false;
  cancelRequested = performance.now() - cancelRequestedAt < 3000;
  cancelRequestedAt = 0;
  finished = null;
  try {
    const stream = await navigator.mediaDevices.getUserMedia({
      audio: { deviceId: deviceId ? { exact: deviceId } : undefined, channelCount: 1, echoCancellation: true, noiseSuppression: true },
    });
    const ctx = new AudioContext({ sampleRate: RATE });
    await ctx.audioWorklet.addModule(URL.createObjectURL(new Blob([workletSource], { type: 'text/javascript' })));
    const source = ctx.createMediaStreamSource(stream);
    const node = new AudioWorkletNode(ctx, 'devtools-tap');
    const analyser = ctx.createAnalyser();
    analyser.fftSize = 256;
    const chunks = [];
    node.port.onmessage = (e) => chunks.push(e.data);
    source.connect(node);
    source.connect(analyser);

    const label = stream.getAudioTracks()[0]?.label || 'Microphone';
    rec = { stream, ctx, node, analyser, chunks, started: performance.now(), label, timer: 0, raf: 0 };
    state = 'recording';
    note(`microphone open: ${label}${cancelRequested ? ', cancel requested' : stopRequested ? ', stop requested' : ''}`);
    rec.timer = setInterval(tick, 250);
    drawWave();
    // Esc, or letting go of the key or button, may have happened while the microphone was starting.
    if (cancelRequested) setTimeout(cancelRecording, 0);
    else if (stopRequested) setTimeout(stopRecording, 0);
    return label;
  } catch (err) {
    state = 'idle';
    note(`microphone failed: ${err?.name} ${err?.message}`);
    throw new Error(err?.name === 'NotAllowedError' ? 'Microphone access was denied.' : err?.name === 'NotFoundError' ? 'No microphone found.' : (err?.message || 'The microphone could not start.'));
  }
}

// Ends the recording and tells .NET how long it was; .NET then calls takeAudio().
export async function stopRecording() {
  note('stopRecording');
  if (state === 'starting') { stopRequested = true; return; }
  if (state !== 'recording') return;
  const r = await finish();
  const pcm = resample(join(r.chunks), r.ctx.sampleRate, RATE);
  finished = pcm;
  dotnet?.invokeMethodAsync('OnRecordingFinished', pcm.length / RATE);
}

export async function cancelRecording() {
  note('cancelRecording');
  if (state === 'starting') { cancelRequested = true; return; }
  if (state !== 'recording') return;
  await finish();
  finished = null;
  dotnet?.invokeMethodAsync('OnRecordingCancelled');
}

// The last recording as raw little-endian float32 bytes (.NET reads it as an IJSStreamReference).
export function takeAudio() {
  const pcm = finished ?? new Float32Array(0);
  finished = null;
  return new Uint8Array(pcm.buffer, pcm.byteOffset, pcm.byteLength);
}

async function finish() {
  const r = rec;
  rec = null;
  state = 'idle';
  stopRequested = cancelRequested = false;
  endedAt = performance.now();
  clearInterval(r.timer);
  cancelAnimationFrame(r.raf);
  r.stream.getTracks().forEach(t => t.stop());
  await r.ctx.close();
  return r;
}

function tick() {
  if (!rec) return;
  const seconds = (performance.now() - rec.started) / 1000;
  const el = document.getElementById('rec-time');
  if (el) el.textContent = clock(seconds);
  if (seconds >= MAX_SECONDS) stopRecording();
}

// Live waveform: 48 bars from the analyser's time-domain data, drawn straight into #wave.
function drawWave() {
  if (!rec) return;
  const wave = document.getElementById('wave');
  if (wave) {
    if (wave.childElementCount === 0) {
      for (let i = 0; i < 48; i++) wave.appendChild(document.createElement('i'));
    }
    const data = new Uint8Array(rec.analyser.fftSize);
    rec.analyser.getByteTimeDomainData(data);
    const step = Math.floor(data.length / wave.childElementCount);
    [...wave.children].forEach((bar, i) => {
      let peak = 0;
      for (let j = i * step; j < (i + 1) * step; j++) peak = Math.max(peak, Math.abs(data[j] - 128));
      bar.style.height = Math.max(8, Math.min(100, peak * 2.2)) + '%';
    });
  }
  rec.raf = requestAnimationFrame(drawWave);
}

function join(chunks) {
  const out = new Float32Array(chunks.reduce((n, c) => n + c.length, 0));
  let offset = 0;
  for (const c of chunks) { out.set(c, offset); offset += c.length; }
  return out;
}

// Linear-interpolation resample; only used when the browser ignores the 16 kHz AudioContext request.
function resample(input, from, to) {
  if (from === to) return input;
  const ratio = from / to;
  const out = new Float32Array(Math.floor(input.length / ratio));
  for (let i = 0; i < out.length; i++) {
    const x = i * ratio, i0 = Math.floor(x), t = x - i0;
    out[i] = input[i0] * (1 - t) + (input[i0 + 1] ?? input[i0]) * t;
  }
  return out;
}

function clock(seconds) {
  const s = Math.floor(seconds);
  return Math.floor(s / 60) + ':' + String(s % 60).padStart(2, '0');
}

// ---- keyboard and pointer -----------------------------------------------------------------------------------

function inTextField(e) {
  const t = e.composedPath()[0];
  return t instanceof HTMLElement && (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName));
}

function onKeyDown(e) {
  if (e.key === 'Escape' || e.code === 'KeyM' || e.key === 'Alt') note(`keydown ${e.key}${e.altKey ? ' (Alt held)' : ''}${e.repeat ? ' repeat' : ''}`);
  if (!dotnet || e.isComposing) return;

  // Esc cancels a recording. The shell only handles Esc when a dialog is open.
  // .NET renders data-mode="recording" before its startRecording() call reaches this module, so for a moment the page
  // shows a recording while `state` is still idle. Esc then must not fall through to "stop the reply": remember it, and
  // startRecording() cancels as soon as the microphone is open. (Just after a recording ended the attribute can still
  // be there too; that Esc is simply swallowed.)
  const recordingShown = !!document.querySelector('[data-mode=recording]');
  if (e.key === 'Escape' && (state !== 'idle' || recordingShown)) {
    e.preventDefault();
    if (state !== 'idle') cancelRecording();
    else if (performance.now() - endedAt > 1000) cancelRequestedAt = performance.now();
    return;
  }

  // v1.11.0: Esc stops a running reply, from anywhere on the page (the composer included) — after the shell's
  // overlays (palette, Settings, dialogs: the shell closes those first) and before the drawer closes. The inline item
  // editor and the quick-add row keep Esc as "cancel this edit". The panel's data-running attribute is the flag.
  // v1.12.0: the same Esc cancels follow-up questions waiting for an answer (data-waiting).
  if (e.key === 'Escape' && document.querySelector('#assistant[data-running], #assistant[data-waiting]') && !document.querySelector('.overlay, .drawer-wrap, .app.is-nav-open')
      && !(e.target instanceof Element && e.target.closest('.item-edit, .quick-add, .time-pop'))) {
    e.preventDefault();
    dotnet.invokeMethodAsync('OnStopReply');
    return;
  }

  // v1.12.0: ↑/↓ on a question's option buttons move the focus (in .NET, QuestionCard); stop them scrolling the panel.
  if ((e.key === 'ArrowUp' || e.key === 'ArrowDown') && e.target instanceof Element && e.target.closest('#question-card .opt')) {
    e.preventDefault();
  }

  // Esc closes the open Assistant drawer. The shell's dialogs (palette, Settings, help) and its navigation drawer
  // come first: the shell handles Esc for those, and they sit on top of the Assistant.
  if (e.key === 'Escape' && assistantDrawerOpen() && !document.querySelector('.overlay, .drawer-wrap, .app.is-nav-open')) {
    e.preventDefault();
    dotnet.invokeMethodAsync('OnCloseAssistant');
    return;
  }

  // "G then T" shows Today. Single letters never fire while typing.
  if (!e.ctrlKey && !e.metaKey && !e.altKey && !inTextField(e) && !document.querySelector('.overlay, .drawer-wrap')) {
    if (e.code === 'KeyG') { gPressedAt = performance.now(); return; }
    if (e.code === 'KeyT' && performance.now() - gPressedAt < 1200) {
      gPressedAt = 0;
      goToTodayAt = performance.now();
      e.preventDefault();
      dotnet.invokeMethodAsync('OnShowToday');
    }
  }
}

// Hold to talk: Alt+M starts recording (a page shortcut handled in .NET); letting go of M or Alt stops it.
function onKeyUp(e) {
  if (e.code === 'KeyM' || e.key === 'Alt') note(`keyup ${e.key}`);
  if (state !== 'idle' && (e.code === 'KeyM' || e.key === 'Alt')) stopRecording();
}

function onPointerUp() {
  if (state !== 'idle' && document.querySelector('.mic-btn.is-held')) {
    note('pointerup on a held mic button');
    document.querySelector('.mic-btn.is-held')?.classList.remove('is-held');
    stopRecording();
  }
}

// Marks the mic button as held, so a pointerup anywhere (even outside the button) stops the recording.
export function holdMic() {
  document.querySelector('.mic-btn')?.classList.add('is-held');
}

// Enter sends, Shift+Enter is a new line. Mod+Enter is a page shortcut handled by the shell.
function onCaptureKeyDown(e) {
  if (e.target?.id !== 'capture-input' || e.isComposing) return;
  if (e.key === 'Enter' && !e.shiftKey && !e.ctrlKey && !e.metaKey && !e.altKey) {
    e.preventDefault();
    dotnet?.invokeMethodAsync('OnCaptureEnter', e.target.value);
  }
}

// For the browser tests' failure messages: where the recording is, and how it got there.
export function debugState() {
  return { state, stopRequested, cancelRequested, attached: dotnet !== null, trace: [...trace] };
}

// ---- Assistant panel: follow new messages -------------------------------------------------------------------

// How close to the bottom (px) still counts as "at the bottom", so a pixel of rounding doesn't stop the follow.
const PIN_SLACK = 48;
let rail = null; // { el, observer, onScroll }

// Keeps #assistant-body scrolled to the newest message (newest at the bottom, as in any chat). A new capture always scrolls into view (you just sent it);
// streamed text and action cards only follow while you are already at the bottom, so reading older messages
// isn't interrupted.
// DEV NOTE: a MutationObserver watches the DOM Blazor writes, instead of calling JS from C# after every render:
// a streamed answer re-renders many times, and this needs no round trip. It is the browser-side cousin of React's
// useLayoutEffect; "pinned" is updated on scroll because by the time the observer runs the content has grown.
function followRail() {
  unfollowRail();
  const el = document.getElementById('assistant-body');
  if (!el) return;
  let pinned = true;
  const toBottom = () => { el.scrollTop = el.scrollHeight; pinned = true; }; // instant: a smooth scroll would unpin midway
  const onScroll = () => { pinned = el.scrollHeight - el.scrollTop - el.clientHeight <= PIN_SLACK; };
  const observer = new MutationObserver(records => {
    const sent = records.some(r => [...r.addedNodes].some(n => n instanceof Element && n.classList.contains('capture-msg')));
    if (sent || pinned) toBottom();
  });
  observer.observe(el, { childList: true, subtree: true, characterData: true });
  // The body also shrinks when the composer grows (a longer draft, v1.11's "Your message is back" note): stay pinned.
  const resized = new ResizeObserver(() => { if (pinned) toBottom(); });
  resized.observe(el);
  el.addEventListener('scroll', onScroll, { passive: true });
  rail = { el, observer, resized, onScroll };
  toBottom(); // today's earlier messages: open at the newest
}

function unfollowRail() {
  if (!rail) return;
  rail.observer.disconnect();
  rail.resized.disconnect();
  rail.el.removeEventListener('scroll', rail.onScroll);
  rail = null;
}

// ---- small helpers ------------------------------------------------------------------------------------------

export function isNarrow() {
  return window.matchMedia(NARROW).matches;
}

function assistantDrawerOpen() {
  return isNarrow() && document.querySelector('.tr-rail.is-open') !== null;
}

// Focuses the composer: the transcript while reviewing a recording, otherwise the text box. preventScroll, because
// the drawer may still be sliding in and the browser would otherwise scroll a parent to reach it.
export function focusComposer() {
  const el = document.getElementById('transcript-view') ?? document.getElementById('capture-input');
  if (!el) return false;
  el.focus({ preventScroll: true });
  return true;
}

export function focus(selector) {
  const el = document.querySelector(selector);
  if (!el) return false;
  el.focus();
  if (el.select && el.tagName === 'INPUT') el.select();
  return true;
}

export function scrollIntoView(selector) {
  document.querySelector(selector)?.scrollIntoView({ block: 'nearest' });
}

// The edited transcript (a contenteditable element) as plain text.
export function readText(selector) {
  return document.querySelector(selector)?.innerText ?? '';
}

export async function copyText(text) {
  try {
    await navigator.clipboard.writeText(text);
    return true;
  } catch {
    // Older WebViews without the async clipboard: a hidden textarea and execCommand.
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

// ---- Settings → Voice: microphones and the input level meter ------------------------------------------------

// Device labels are only visible after microphone permission was granted once; ask for it first.
export async function listMicrophones() {
  try {
    const probe = await navigator.mediaDevices.getUserMedia({ audio: true });
    probe.getTracks().forEach(t => t.stop());
  } catch {
    // Without permission the list still has ids, only no names.
  }
  const devices = await navigator.mediaDevices.enumerateDevices();
  return devices.filter(d => d.kind === 'audioinput').map((d, i) => ({ id: d.deviceId, label: d.label || `Microphone ${i + 1}` }));
}

// Shows the live input level on the bars inside `selector` for a few seconds ("Test").
export async function startLevelMeter(deviceId, selector, seconds) {
  stopLevelMeter();
  const stream = await navigator.mediaDevices.getUserMedia({ audio: { deviceId: deviceId ? { exact: deviceId } : undefined } });
  const ctx = new AudioContext();
  const analyser = ctx.createAnalyser();
  analyser.fftSize = 512;
  ctx.createMediaStreamSource(stream).connect(analyser);
  const data = new Uint8Array(analyser.fftSize);
  meter = { stream, ctx, raf: 0, until: performance.now() + seconds * 1000 };
  const draw = () => {
    if (!meter) return;
    analyser.getByteTimeDomainData(data);
    let sum = 0;
    for (const v of data) sum += ((v - 128) / 128) ** 2;
    const level = Math.min(1, Math.sqrt(sum / data.length) * 6);
    const bars = document.querySelectorAll(selector + ' i');
    bars.forEach((bar, i) => {
      const on = level * bars.length > i;
      bar.style.height = (20 + i * (80 / bars.length)) + '%';
      bar.style.background = on ? '' : 'var(--border-strong)';
    });
    if (performance.now() > meter.until) { stopLevelMeter(); return; }
    meter.raf = requestAnimationFrame(draw);
  };
  draw();
  return stream.getAudioTracks()[0]?.label ?? '';
}

export function stopLevelMeter() {
  if (!meter) return;
  cancelAnimationFrame(meter.raf);
  meter.stream.getTracks().forEach(t => t.stop());
  meter.ctx.close();
  meter = null;
}

// v1.15.0: true right after "G then T" (see goToTodayAt).
export function wasGoToToday() {
  return performance.now() - goToTodayAt < 500;
}

// v1.15.0: where the Edit time popover goes: under the element, its right edge on the element's right edge, in the
// coordinates of the scrolling view (so it scrolls with the row). Null when the element is gone.
export function popoverAnchor(selector, width) {
  const el = document.querySelector(selector);
  const scroller = el?.closest('.tr-scroll');
  if (!el || !scroller) return null;
  const r = el.getBoundingClientRect();
  const s = scroller.getBoundingClientRect();
  const left = Math.max(8, Math.min(r.right - s.left + scroller.scrollLeft - width, scroller.clientWidth - width - 8));
  return { left: Math.round(left), top: Math.round(r.bottom - s.top + scroller.scrollTop + 6) };
}
