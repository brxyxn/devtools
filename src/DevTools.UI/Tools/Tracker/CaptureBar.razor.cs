using System.Diagnostics;
using System.Globalization;
using DevTools.AI.Voice;
using DevTools.Core.Shell;
using DevTools.Core.Tracker;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;

namespace DevTools.UI.Tools.Tracker;

/// <summary>What the capture bar shows.</summary>
public enum CaptureMode
{
    Text,
    Recording,
    Transcribing,
    Review,
}

public sealed partial class CaptureBar
{
    private static readonly KeyChord _escape = new("Escape");
    private static readonly KeyChord _send = new("Mod+Enter");
    private static readonly KeyChord _enter = new("Enter");
    private static readonly KeyChord _talk = new("Alt+M");
    private static readonly KeyChord _newLine = new("Shift+Enter");

    [CascadingParameter] public TrackerPage Page { get; set; } = default!;

    // DEV NOTE: ILogger<T> names the log category after the class (DevTools.UI.Tools.Tracker.CaptureBar), like a Go
    // slog.With("component", ...) logger. The recording steps log at Debug: off in normal runs, and the browser tests
    // keep them in memory to explain a failed recording (v1.15.1).
    [Inject] private ILogger<CaptureBar> Log { get; set; } = default!;

    public CaptureMode Mode { get; private set; } = CaptureMode.Text;

    private DotNetObjectReference<CaptureBar>? _callbacks;
    private string _text = "";
    private bool _sending;
    private string? _micLabel;
    private string? _voiceError;
    private double _audioSeconds;
    private int _progress;
    private readonly Stopwatch _transcribeTimer = new();
    private Timer? _ticker;
    private Transcript? _transcript;
    private int _transcriptVersion;
    private CancellationTokenSource? _transcribeCancel;
    private CancellationTokenSource? _draftSave;
    private Task _draftSaving = Task.CompletedTask;
    private bool _putBack;
    private bool _focusAfterRender;

    // Two rows to start; grows with each line up to the CSS max-height (160 px), then scrolls. Browsers with
    // `field-sizing: content` (tracker.css) also grow for wrapped lines.
    private int Rows => Math.Clamp(_text.Count(c => c == '\n') + 1, 2, 7);

    private string TalkTip => $"Hold to talk ({_talk.ToDisplayString(Page.Platform)})";

    // The button's key labels are hidden when the panel is narrow (tracker.css), so the tooltip carries them too.
    private string SendTip(KeyChord keys) => $"{(Page.AiReady ? "Send" : "Add task")} ({keys.ToDisplayString(Page.Platform)})";

    private string TranscribingText =>
        $"Transcribing {Clock(_audioSeconds)} of audio with Whisper {Voice.Model ?? "base"} on this device…" +
        (Voice.Readiness switch
        {
            VoiceReadiness.Downloading => " (downloading the model first)",
            VoiceReadiness.Preparing => " (preparing voice)",
            _ => "",
        });

    private string ElapsedText => $"{_transcribeTimer.Elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s";

    private string TranscriptInfo => _transcript is null
        ? ""
        : $"{Clock(_transcript.Audio.TotalSeconds)} · Whisper {_transcript.Model}";

    private string? TranscriptLanguage => _transcript is null ? null : LanguageName(_transcript.Language);

    // DEV NOTE: a RenderFragment is a delegate that writes markup into a RenderTreeBuilder — what a .razor file
    // compiles to. Writing one by hand is handy for small dynamic markup, like building React elements without JSX.
    private RenderFragment TranscriptMarkup => builder =>
    {
        // Sequence numbers are fixed per source line (not a counter), so the diff can match nodes across renders.
        var words = _transcript?.Words ?? [];
        for (var i = 0; i < words.Count; i++)
        {
            if (i > 0)
            {
                builder.AddContent(0, " ");
            }

            if (words[i].LowConfidence)
            {
                builder.OpenElement(1, "span");
                builder.AddAttribute(2, "class", "lowconf");
                builder.AddContent(3, words[i].Text);
                builder.CloseElement();
            }
            else
            {
                builder.AddContent(4, words[i].Text);
            }
        }
    };

    protected override async Task OnInitializedAsync()
    {
        Page.Composer = this;
        _text = await State.GetAsync<string>(TrackerPage.ToolId, "draft") ?? "";
        Voice.Changed += OnVoiceChanged;
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (firstRender)
        {
            _callbacks = DotNetObjectReference.Create(this);
            await Js.InitAsync(_callbacks);
        }

        if (_focusAfterRender)
        {
            // After the render, so the text box already holds the text that was put back.
            _focusAfterRender = false;
            await Js.FocusComposerAsync();
        }
    }

    /// <summary>
    /// v1.11.0: a stopped message comes back to be fixed and sent again — unless the user already typed (or
    /// recorded) something new while it ran; that draft wins. Voice captures come back as their transcript text.
    /// </summary>
    /// <param name="stopped">The stopped capture.</param>
    /// <param name="replaceDraft">v1.12.0: cancelled questions: the box held a half-typed answer, not a new message.</param>
    public void PutBack(CaptureMessage stopped, bool replaceDraft = false)
    {
        if (stopped.Source == CaptureSource.Plan || Mode != CaptureMode.Text || (!replaceDraft && !string.IsNullOrWhiteSpace(_text)))
        {
            return;
        }

        _text = stopped.Text;
        _putBack = true;
        _focusAfterRender = true;
        SaveDraftLater();
        StateHasChanged();
    }

    private void OnVoiceChanged() => _ = InvokeAsync(StateHasChanged);

    // ---- typing ------------------------------------------------------------------------------------------------

    /// <summary>v1.12.0: ↑ in an empty composer while a question waits moves focus to the last option.</summary>
    private async Task OnComposerKeyDownAsync(KeyboardEventArgs e)
    {
        if (e.Key == "ArrowUp" && !e.ShiftKey && !e.AltKey && !e.CtrlKey && !e.MetaKey && _text.Length == 0 && Page.Question is { } card)
        {
            await card.FocusLastAsync();
        }
    }

    private void OnInput(ChangeEventArgs e)
    {
        _text = e.Value?.ToString() ?? "";
        _putBack &= _text.Length > 0;
        SaveDraftLater();
    }

    /// <summary>Enter in the capture box (from tracker.js, which also stops the newline).</summary>
    [JSInvokable]
    public Task OnCaptureEnter(string value)
    {
        _text = value;
        return InvokeAsync(SendAsync);
    }

    /// <summary>v1.11.0: Esc while a reply runs (from tracker.js; overlays and a recording take Esc first).</summary>
    [JSInvokable]
    public Task OnStopReply() => InvokeAsync(Page.StopReplyAsync);

    /// <summary>Esc while the Assistant drawer is open (from tracker.js; the shell's dialogs take Esc first).</summary>
    [JSInvokable]
    public Task OnCloseAssistant() => InvokeAsync(Page.CloseAssistant);

    /// <summary>"G then T" from tracker.js.</summary>
    [JSInvokable]
    public Task OnShowToday() => InvokeAsync(() => Page.ShowTabAsync(TrackerTab.Today));

    /// <summary>Send button, Enter, or Mod+Enter: the typed text, or the edited transcript in review mode.</summary>
    public async Task SendAsync()
    {
        // v1.11.0: one reply at a time from the composer. The draft waits until the reply ends or is stopped.
        if (_sending || Page.ReplyRunning)
        {
            Log.LogDebug("Send ignored: {Reason}", _sending ? "already sending" : "a reply is running");
            return;
        }

        var review = Mode == CaptureMode.Review;
        var text = review ? await Js.ReadTextAsync("#transcript-view") : _text;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _sending = true;
        try
        {
            // v1.12.0: while a question waits, what is sent is the answer to it, not a new message.
            var answering = Page.QuestionWaiting;
            if (answering)
            {
                await Page.AnswerQuestionAsync(new FollowUpAnswer(Text: text.Trim()));
            }

            if (answering || await Page.SendCaptureAsync(text.Trim(), review ? CaptureSource.Voice : CaptureSource.Typed))
            {
                if (review)
                {
                    Mode = CaptureMode.Text;
                    _transcript = null;
                }
                else
                {
                    _text = "";
                    _putBack = false;
                    // A save still waiting for its 500 ms would write the sent text back as the draft: cancel it. One
                    // already writing can't be stopped, so let it finish first; otherwise a slow disk lands it after
                    // the delete and the sent text comes back as the draft.
                    _draftSave?.Cancel();
                    await _draftSaving;
                    await State.DeleteAsync(TrackerPage.ToolId, "draft");
                }
            }
        }
        finally
        {
            _sending = false;
        }

        StateHasChanged();
    }

    // The draft survives navigation and restarts; written 500 ms after the last keystroke.
    private void SaveDraftLater()
    {
        _draftSave?.Cancel();
        _draftSave = new CancellationTokenSource();
        _draftSaving = SaveDraftAsync(_text, _draftSave.Token, previous: _draftSaving);
    }

    // DEV NOTE: an async method started from a Blazor event resumes on the component's dispatcher (its
    // SynchronizationContext), so the token check below and SendAsync's Cancel() can't run at the same time. Keeping
    // the Task, not firing and forgetting it, is what lets SendAsync wait for a write in progress (Go: keep the
    // goroutine's done channel and receive from it before the delete).
    private async Task SaveDraftAsync(string text, CancellationToken token, Task previous)
    {
        try
        {
            await Task.Delay(500, token);
            await previous; // an older write still running must not land after this one
            if (token.IsCancellationRequested)
            {
                return;
            }

            await State.SetAsync(TrackerPage.ToolId, "draft", text);
        }
        catch (OperationCanceledException)
        {
            // A newer keystroke or a send replaced this save.
        }
        catch (Exception)
        {
            // The draft is a convenience: a failed write loses only it, never the message or the send (as before,
            // when this ran unobserved on the thread pool).
        }
    }

    // ---- voice -------------------------------------------------------------------------------------------------

    private async Task OnMicDown(PointerEventArgs e)
    {
        await Js.HoldMicAsync();
        await StartRecordingAsync();
    }

    /// <summary>Starts recording (mic button, Alt+M, palette, Re-record). Release, the stop button or 2:00 ends it.</summary>
    public async Task StartRecordingAsync()
    {
        Log.LogDebug("Recording requested in {Mode} mode", Mode);
        if (Mode == CaptureMode.Recording)
        {
            return;
        }

        _voiceError = null;
        _micLabel = null;
        Mode = CaptureMode.Recording;
        StateHasChanged();

        // The first recording downloads (or loads) the model while the user speaks.
        _ = Voice.PrepareAsync();
        try
        {
            var device = await Settings.GetAsync<string?>(VoiceSettingKeys.Microphone, null);
            _micLabel = await Js.StartRecordingAsync(device);
            Log.LogDebug("Recording started on {Microphone}; mode is now {Mode}", _micLabel, Mode);
        }
        catch (JSException ex)
        {
            Mode = CaptureMode.Text;
            _voiceError = ex.Message.Split('\n')[0];
            Log.LogDebug("Recording could not start: {Error}", _voiceError);
        }

        StateHasChanged();
    }

    private Task StopRecordingAsync() => Js.StopRecordingAsync();

    [JSInvokable]
    public Task OnRecordingCancelled() => InvokeAsync(() =>
    {
        Log.LogDebug("Recording cancelled (was {Mode})", Mode);
        Mode = _transcript is null ? CaptureMode.Text : CaptureMode.Review;
        Toasts.Show("Recording cancelled", "x");
        StateHasChanged();
    });

    /// <summary>tracker.js finished the recording; fetch the samples and transcribe them on this machine.</summary>
    [JSInvokable]
    public Task OnRecordingFinished(double seconds) => InvokeAsync(async () =>
    {
        Log.LogDebug("Recording finished after {Seconds:0.00} s (was {Mode})", seconds, Mode);
        if (seconds < 0.3)
        {
            Mode = CaptureMode.Text;
            Toasts.Show("Hold the button (or Alt+M) while you speak", "mic");
            StateHasChanged();
            return;
        }

        _audioSeconds = seconds;
        _progress = 0;
        Mode = CaptureMode.Transcribing;
        _transcribeTimer.Restart();
        _ticker = new Timer(_ => InvokeAsync(StateHasChanged), null, 100, 100);
        StateHasChanged();

        try
        {
            var samples = await Js.TakeAudioAsync();
            _transcribeCancel = new CancellationTokenSource();
            // DEV NOTE: Progress<T> captures the current synchronization context and posts each Report back to it,
            // so the callback already runs on this component's render queue.
            var progress = new Progress<int>(p => _progress = p);
            _transcript = await Transcription.TranscribeAsync(samples, progress, _transcribeCancel.Token);
            _transcriptVersion++;
            if (_transcript.Text.Length == 0)
            {
                _voiceError = "No speech was recognised. Try again a little closer to the microphone.";
                Mode = CaptureMode.Text;
            }
            else
            {
                Mode = CaptureMode.Review;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _voiceError = ex.Message;
            Mode = CaptureMode.Text;
        }
        finally
        {
            _transcribeTimer.Stop();
            _ticker?.Dispose();
            _ticker = null;
        }

        StateHasChanged();
    });

    private void Discard()
    {
        _transcript = null;
        Mode = CaptureMode.Text;
    }

    private static string Clock(double seconds)
    {
        var s = (int)Math.Round(seconds);
        return $"{s / 60}:{s % 60:00}";
    }

    private static string LanguageName(string code) => code switch
    {
        "en" => "English",
        "es" => "Spanish",
        "auto" => "Auto-detected",
        _ => code,
    };

    public async ValueTask DisposeAsync()
    {
        if (Page.Composer == this)
        {
            Page.Composer = null;
        }

        Voice.Changed -= OnVoiceChanged;
        _ticker?.Dispose();
        _transcribeCancel?.Cancel();
        _transcribeCancel?.Dispose();
        if (_callbacks is not null)
        {
            try
            {
                await Js.DetachAsync();
            }
            catch (JSDisconnectedException)
            {
                // Tab closed.
            }

            _callbacks.Dispose();
        }
    }
}
