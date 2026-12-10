namespace DevTools.UI.Editor;

public enum MarkerSeverity
{
    Error,
    Warning,
    Info,
    Hint,
}

/// <summary>
/// A squiggle in a <see cref="CodeEditor"/> with a hover message, e.g. a JSON parse error. Lines and columns are
/// 1-based, as editors show them. Without an end, the marker covers the word at the position.
/// </summary>
/// <remarks>
/// <c>Inline</c>:
/// Text shown after the end of the line, with the whole line tinted in the severity's colour (the JSON
/// Validator's "Expected ',' … — line 14, column 5"). Null: squiggle and hover only.
/// </remarks>
// DEV NOTE: a positional record is an immutable data class with value equality: two markers with the same values
// are Equal, so the editor can skip sending an unchanged list (TS would need a deep-equal helper for that).
public sealed record EditorMarker(
    int Line,
    int Column,
    string Message,
    MarkerSeverity Severity = MarkerSeverity.Error,
    int? EndLine = null,
    int? EndColumn = null,
    string? Inline = null);

/// <summary>
/// A styled range in a <see cref="CodeEditor"/> with no message: a CSS class on the text from <see cref="Column"/> to
/// <see cref="EndColumn"/> (exclusive) of one line, 1-based. The class must be styled under <c>.code-editor</c>, e.g.
/// <c>dt-renamed</c> (dotted accent underline) in app.css.
/// </summary>
public sealed record EditorHighlight(int Line, int Column, int EndColumn, string ClassName);
