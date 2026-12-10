namespace DevTools.Core.Mermaid;

/// <summary>What a diagram's header line declares (<c>flowchart TD</c> → <see cref="Flowchart"/>).</summary>
public enum DiagramKind
{
    /// <summary>No header yet (empty source, or only comments).</summary>
    Unknown,
    Flowchart,
    Sequence,
    Class,
    EntityRelationship,
    State,
    Gantt,

    /// <summary>Any other Mermaid diagram (pie, mindmap, timeline …); <see cref="MermaidSource.KindLabel(string)"/> names it.</summary>
    Other,
}

/// <summary>
/// The preview theme, saved per diagram. <see cref="Match"/> follows the app's light/dark theme; the others are
/// Mermaid's built-in themes. Stored as lower-case text (<c>match</c>, <c>forest</c> …).
/// </summary>
// DEV NOTE: enums are persisted as their names, never their numbers (as with the tracker's enums), so adding a member
// in the middle later does not change what old rows mean.
public enum DiagramTheme
{
    Match,
    Default,
    Forest,
    Neutral,
    Dark,
}

public enum ExportFormat
{
    Svg,
    Png,
    Pdf,
}

/// <summary>The export dialog's Theme choice: the preview's own theme, or re-rendered light or dark for the file.</summary>
public enum ExportTheme
{
    AsPreviewed,
    ForceLight,
    ForceDark,
}

/// <summary>A "New from template" entry: a whole diagram. <see cref="Source"/> always starts with <see cref="FirstLine"/>.</summary>
public sealed record MermaidTemplate(string Id, string Title, string FirstLine, string Source);

/// <summary>
/// An "Insert snippet at cursor" entry. <see cref="CaretOffset"/> is where the caret goes, counted from the start of
/// <see cref="Text"/>.
/// </summary>
public sealed record MermaidSnippet(string Id, string Title, string Text, int CaretOffset);

/// <summary>The export dialog's choices for one export.</summary>
public sealed record ExportOptions(ExportFormat Format, int Scale, bool Transparent, ExportTheme Theme, string FileName);

/// <summary>Every <c>```mermaid</c> block in a Markdown file: the 1-based line of its opening fence, and its source.</summary>
public sealed record MarkdownExtract(IReadOnlyList<(int Line, string Source)> Blocks);

/// <summary>
/// The outcome of checking a diagram name: <see cref="Ok"/> carries the cleaned name (trimmed, without <c>.mmd</c>).
/// </summary>
// DEV NOTE: an abstract record with nested sealed records is C#'s closest thing to a TypeScript discriminated union
// (`type NameResult = { kind: "ok", name } | { kind: "empty" } | …`). Callers `switch` on the type:
// `result switch { NameResult.Ok ok => …, NameResult.Taken t => …, … }`.
public abstract record NameResult
{
    private NameResult()
    {
    }

    public sealed record Ok(string Name) : NameResult;

    public sealed record Empty : NameResult;

    public sealed record TooLong(int MaxLength) : NameResult;

    public sealed record InvalidChars(char Char) : NameResult;

    /// <summary>Another diagram already has this name (compared without regard to case); <see cref="Existing"/> is its spelling.</summary>
    public sealed record Taken(string Existing) : NameResult;
}

/// <summary>
/// One saved diagram: a row of the <c>Diagram</c> table. The class lives in Core, like the tracker's <c>Item</c>,
/// because the UI uses it and only references Core; <c>DevTools.Data</c> maps it to SQLite.
/// </summary>
public sealed class Diagram
{
    /// <summary>A version 7 GUID: time-ordered, so new rows land at the end of the primary-key index.</summary>
    public Guid Id { get; set; }

    /// <summary>Without the <c>.mmd</c> extension; unique, compared without regard to case.</summary>
    public required string Name { get; set; }

    public required string Source { get; set; }

    public DiagramTheme Theme { get; set; }

    public DateTime CreatedUtc { get; set; }

    public DateTime UpdatedUtc { get; set; }

    public Diagram Clone() => (Diagram)MemberwiseClone();
}

/// <summary>A drawer row: what the list shows, without the whole source.</summary>
public sealed record DiagramSummary(Guid Id, string Name, DiagramKind Kind, string KindLabel, DiagramTheme Theme, DateTime CreatedUtc, DateTime UpdatedUtc);

public enum DiagramSaveResult
{
    Saved,

    /// <summary>Another diagram has the same name (the unique index refused it); nothing was written.</summary>
    NameTaken,
}

/// <summary>Saved diagrams (SQLite in the app, a list in the UI tests).</summary>
// DEV NOTE: every method takes a CancellationToken, .NET's version of Go's ctx: the caller can give up (the page
// closed), and EF passes it down to the SQLite command.
public interface IDiagramRepository
{
    /// <summary>All diagrams, newest change first; <paramref name="filter"/> keeps names containing it (any case).</summary>
    Task<IReadOnlyList<DiagramSummary>> ListAsync(string? filter = null, CancellationToken ct = default);

    Task<Diagram?> GetAsync(Guid id, CancellationToken ct = default);

    /// <summary>
    /// Inserts or updates the row. Sets <see cref="Diagram.UpdatedUtc"/> to now (and <see cref="Diagram.CreatedUtc"/>
    /// on insert) on the object passed in. A name clash returns <see cref="DiagramSaveResult.NameTaken"/> instead of throwing.
    /// </summary>
    Task<DiagramSaveResult> SaveAsync(Diagram diagram, CancellationToken ct = default);

    Task DeleteAsync(Guid id, CancellationToken ct = default);

    /// <summary>Puts a deleted row back exactly as it was: same id, same timestamps (Undo).</summary>
    Task<DiagramSaveResult> RestoreAsync(Diagram diagram, CancellationToken ct = default);
}
