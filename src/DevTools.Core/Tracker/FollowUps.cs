using System.Text.Json;
using System.Text.Json.Serialization;

namespace DevTools.Core.Tracker;

// v1.12.0: follow-up questions. When a message is unclear the AI asks before it changes anything: up to 3 questions,
// each with 2–4 options, and the user may always type their own answer instead. The format is deliberately small, so
// a richer generated UI (for example A2UI) can replace it later; the stored JSON carries a version for that day.

/// <summary>One option of a question: a short label and an optional muted detail ("Payments · used 9× this week").</summary>
public sealed record FollowUpOption(string Label, string? Detail = null);

/// <summary>A question the AI asks before it acts.</summary>
public sealed record FollowUpQuestion(string Question, IReadOnlyList<FollowUpOption> Options);

/// <summary>
/// The user's answer to one question: an option (0-based <see cref="Option"/>), their own words (<see cref="Text"/>),
/// or <see cref="Skipped"/>.
/// </summary>
public sealed record FollowUpAnswer(int? Option = null, string? Text = null, bool Skipped = false)
{
    public static readonly FollowUpAnswer Skip = new(Skipped: true);
}

/// <summary>
/// One <c>ask_user</c> call of a capture: its questions, how many actions the capture had applied before it was asked
/// (so the conversation is replayed in the right order), and the answers once the user gave them.
/// </summary>
public sealed record FollowUpRound(IReadOnlyList<FollowUpQuestion> Questions, int ActionsBefore, IReadOnlyList<FollowUpAnswer>? Answers)
{
    public bool IsAnswered => Answers is not null;
}

/// <summary>
/// Reads and writes a capture's rounds of questions (<see cref="CaptureMessage.QuestionsJson"/>) and answers
/// (<see cref="CaptureMessage.AnswersJson"/>). Shape: <c>{"v":1,"rounds":[…]}</c> in both columns.
/// </summary>
// DEV NOTE: a static helper over two nullable text columns rather than an owned EF type: the JSON is versioned and
// read as a whole, never queried, so a column of JSON (Postgres would use jsonb) is the simplest fit. Like storing a
// json.RawMessage in Go and decoding it on read.
public static class FollowUps
{
    public const int Version = 1;
    public const int MaxQuestions = 3;
    public const int MinOptions = 2;
    public const int MaxOptions = 4;
    public const int MaxLabelLength = 80;
    public const int MaxQuestionLength = 200;

    /// <summary>At most this many <c>ask_user</c> rounds per capture; the next call is refused.</summary>
    public const int MaxRounds = 2;

    /// <summary>What the model reads for a skipped question.</summary>
    public const string SkippedText = "(skipped — use your best judgement)";

    // DEV NOTE: JsonSerializerDefaults.Web = camelCase names and case-insensitive reads, like `json:"label"` tags in Go.
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    private sealed record QuestionsDoc(int V, List<QuestionsRound> Rounds);

    private sealed record QuestionsRound(int ActionsBefore, List<FollowUpQuestion> Questions);

    private sealed record AnswersDoc(int V, List<List<FollowUpAnswer>> Rounds);

    /// <summary>Every round of the capture, oldest first. Empty when it never asked.</summary>
    public static IReadOnlyList<FollowUpRound> Rounds(CaptureMessage capture)
    {
        var questions = Read<QuestionsDoc>(capture.QuestionsJson)?.Rounds ?? [];
        var answers = Read<AnswersDoc>(capture.AnswersJson)?.Rounds ?? [];
        return [.. questions.Select((r, i) => new FollowUpRound(r.Questions, r.ActionsBefore, i < answers.Count ? answers[i] : null))];
    }

    /// <summary>The round waiting for answers, if any (only the newest round can be open).</summary>
    public static FollowUpRound? Open(CaptureMessage capture) => Rounds(capture) is [.., { IsAnswered: false } last] ? last : null;

    /// <summary>Adds a round of questions (the model just called <c>ask_user</c>).</summary>
    public static void Ask(CaptureMessage capture, IReadOnlyList<FollowUpQuestion> questions)
    {
        var doc = Read<QuestionsDoc>(capture.QuestionsJson) ?? new QuestionsDoc(Version, []);
        doc.Rounds.Add(new QuestionsRound(capture.Actions.Count, [.. questions]));
        capture.QuestionsJson = JsonSerializer.Serialize(doc, _json);
    }

    /// <summary>Stores the answers to the open round.</summary>
    public static void Answer(CaptureMessage capture, IReadOnlyList<FollowUpAnswer> answers)
    {
        var doc = Read<AnswersDoc>(capture.AnswersJson) ?? new AnswersDoc(Version, []);
        doc.Rounds.Add([.. answers]);
        capture.AnswersJson = JsonSerializer.Serialize(doc, _json);
    }

    /// <summary>Null when the answers fit the questions; otherwise why not (the REST API's 400).</summary>
    public static string? Validate(IReadOnlyList<FollowUpQuestion> questions, IReadOnlyList<FollowUpAnswer> answers)
    {
        if (answers.Count != questions.Count)
        {
            return $"Expected {questions.Count} {(questions.Count == 1 ? "answer" : "answers")}, got {answers.Count}.";
        }

        for (var i = 0; i < answers.Count; i++)
        {
            var a = answers[i];
            if (a.Skipped)
            {
                continue;
            }

            if (a.Option is { } o && (o < 0 || o >= questions[i].Options.Count))
            {
                return $"Answer {i + 1}: option {o} does not exist (0 to {questions[i].Options.Count - 1}).";
            }

            if (a.Option is null && string.IsNullOrWhiteSpace(a.Text))
            {
                return $"Answer {i + 1}: give an option, a text or skipped.";
            }
        }

        return null;
    }

    /// <summary>The answer as words: the option's label, the typed text, or <see cref="SkippedText"/>.</summary>
    public static string Describe(FollowUpQuestion question, FollowUpAnswer answer) => answer switch
    {
        { Skipped: true } => SkippedText,
        { Option: { } o } when o >= 0 && o < question.Options.Count => question.Options[o].Label,
        { Text: { } t } when !string.IsNullOrWhiteSpace(t) => t.Trim(),
        _ => SkippedText,
    };

    /// <summary>The result of an answered <c>ask_user</c> call, as the model reads it.</summary>
    public static string ResultText(FollowUpRound round)
    {
        if (round.Answers is not { } answers)
        {
            return "The user cancelled the questions. Nothing more was changed.";
        }

        var lines = new List<string> { "The user answered:" };
        for (var i = 0; i < round.Questions.Count; i++)
        {
            var answer = i < answers.Count ? answers[i] : FollowUpAnswer.Skip;
            var typed = answer is { Option: null, Skipped: false } ? " (typed)" : "";
            lines.Add($"{i + 1}. {round.Questions[i].Question} → {Describe(round.Questions[i], answer)}{typed}");
        }

        return string.Join('\n', lines);
    }

    private static T? Read<T>(string? json)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(json, _json);
        }
        catch (JsonException)
        {
            // A newer, richer format (v2+) or a damaged row: show the capture without its questions rather than fail.
            return null;
        }
    }
}
