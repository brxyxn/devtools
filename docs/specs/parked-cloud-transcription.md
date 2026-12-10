# Parked — Cloud transcription (was v1.10.0)

> **Parked (2026-12-08).** This spec is kept for reference but is not on the roadmap. It has no version number now; see "Parked" in [ROADMAP.md](../ROADMAP.md). If it comes back, give it the next free version and rename this file.

Roadmap row: Cloud transcription (OpenAI / Azure speech) selectable alongside local Whisper. Design: Voice section of Settings in the **Home and Shell** frames in the Penpot design (approved 2026-12-02). The mockup shows only local Whisper; this version adds an engine choice above the model list, in the same style as the AI provider cards.

## Goal

Let the user pick a cloud speech engine when local Whisper is too slow or inaccurate on their machine, without changing how capture works.

## Fixes from the earlier projects
- None specific. App-wide rules apply: keys stored through `ISecretStore`, never logged; errors keep the user's audio and text.

## Behaviour
- Settings → Voice gets an **Engine** segmented control: **Local (Whisper)** · **OpenAI** · **Azure AI Speech**. Local stays the default.
- Local keeps the v1.0.0 model list. OpenAI shows model ID (free text, suggestion `gpt-4o-transcribe` — verify the current name in session) and reuses the OpenAI key from AI providers, or its own key if set. Azure shows region / endpoint and key.
- Each cloud engine has **Test transcription**: records 3 s from the selected mic, sends it, and shows the text and latency, or the error with a fix hint.
- The Voice section's description changes with the engine: "Audio never leaves this machine" (local) vs "Audio is sent to OpenAI / Azure for transcription" (cloud).
- Capture states are unchanged. The Transcribing line names the engine: "Transcribing 0:14 with OpenAI…".
- If the cloud engine fails, the edit-transcript state shows an error callout with **Retry**, **Use local Whisper** and **Discard**. The audio stays in memory until one is chosen.
- Low-confidence underlines only appear when the engine returns word confidence.

## Shortcuts
No new shortcuts.

## Command palette actions
- Settings: Voice engine
- Switch voice engine to local Whisper

## Data
- `Setting` keys: `voice.engine` (`local` | `openai` | `azure`), `voice.openai.model`, `voice.azure.endpoint`; keys in `Secret`.
- `DevTools.AI`: `OpenAITranscriber`, `AzureSpeechTranscriber`, both implementing `ITranscriber` from v1.0.0 (`Task<Transcript> TranscribeAsync(ReadOnlyMemory<float> pcm16kMono, TranscribeOptions o, CancellationToken ct)`). Audio is encoded to WAV for upload. A factory picks the engine from settings.

## Tests
- xUnit: engine selection from settings; WAV encoding header and length for 1 s of PCM; error mapping (401 / 429 / timeout) to user messages.
- Fake HTTP handler tests for both cloud transcribers.
- bUnit: Voice section switches fields and the privacy text by engine.

## Acceptance criteria
- [ ] Choosing OpenAI with a valid key and holding to talk produces a transcript, and the Transcribing line names OpenAI.
- [ ] Choosing Azure AI Speech with endpoint and key works the same way.
- [ ] Test transcription reports text and latency, or a clear error.
- [ ] A cloud failure offers Retry and "Use local Whisper", and no audio is lost.
- [ ] Switching back to Local needs no network.

## Out of scope
- Streaming partial transcripts; speaker diarisation; other vendors.
