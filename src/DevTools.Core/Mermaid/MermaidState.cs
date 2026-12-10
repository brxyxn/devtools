namespace DevTools.Core.Mermaid;

/// <summary>The Mermaid Editor's limits and timings, from the v1.9.0 spec.</summary>
public static class MermaidLimits
{
    /// <summary>Re-render this long after typing stops.</summary>
    public const int DebounceMs = 250;

    /// <summary>"Rendering…" shows in the status bar when a render takes longer than this.</summary>
    public const int SlowRenderMs = 300;

    /// <summary>mermaid's <c>maxTextSize</c>; longer source is not rendered at all.</summary>
    public const int MaxSourceChars = 200_000;

    /// <summary>mermaid's <c>maxEdges</c>.</summary>
    public const int MaxEdges = 2000;

    /// <summary>Largest file accepted by Open file and drop.</summary>
    public const int MaxFileBytes = 1024 * 1024;

    /// <summary>The working copy is written to tool state this long after the last change.</summary>
    public static readonly TimeSpan DraftDelay = TimeSpan.FromSeconds(1);

    /// <summary>The split's default, minimum and maximum source width, and one arrow-key step, in percent.</summary>
    public const double DefaultSplit = 40;
    public const double MinSplit = 20;
    public const double MaxSplit = 75;
    public const double SplitStep = 5;

    /// <summary>The drawer list draws only the visible rows above this many diagrams.</summary>
    public const int VirtualizeAbove = 200;

    /// <summary>Canvas size limit per side; a PNG export above it is scaled down.</summary>
    public const int MaxCanvasPx = 16_384;

    /// <summary>Clamps a split to 20 %–75 %.</summary>
    public static double ClampSplit(double percent) => Math.Clamp(double.IsFinite(percent) ? percent : DefaultSplit, MinSplit, MaxSplit);
}

/// <summary>
/// Tool state <c>ui</c>: which diagram is open, the split, the drawer and the narrow tab. <see cref="DraftIds"/> lists
/// the saved diagrams that have unsaved working copies (<c>draft:&lt;id&gt;</c>), so the drawer can mark them.
/// </summary>
// DEV NOTE: a positional record with defaults: `new MermaidUi()` is the first-run state, and `ui with { DrawerOpen = false }`
// copies it with one change — like `{ ...ui, drawerOpen: false }` in TypeScript.
public sealed record MermaidUi(
    Guid? CurrentDiagramId = null,
    double SplitPercent = MermaidLimits.DefaultSplit,
    bool DrawerOpen = true,
    string NarrowTab = "source",
    IReadOnlyList<Guid>? DraftIds = null);

/// <summary>Tool state <c>draft:&lt;id|new&gt;</c>: an unsaved working copy.</summary>
public sealed record MermaidDraft(string Name, string Source, DiagramTheme Theme);

/// <summary>Tool state <c>export</c>: the export dialog's last choices, also used by the palette's one-shot exports.</summary>
public sealed record ExportPrefs(
    ExportFormat Format = ExportFormat.Png,
    int Scale = 2,
    bool Transparent = true,
    ExportTheme Theme = ExportTheme.AsPreviewed);
