namespace DevTools.UI.Shell;

/// <summary>
/// The shared icon set: Lucide-style 24×24 stroke icons, copied from the Phase 0 mockups' <c>ICONS</c> (the same icons as the Penpot design).
/// <see cref="DevTools.Core.Shell.IToolModule.Icon"/> and every <c>&lt;Icon Name="…"/&gt;</c> refer to these names.
/// </summary>
// DEV NOTE: the spec calls this "the shared sprite". Inline SVG from a C# table renders on the server with no
// extra request and works in bUnit tests; a separate icons.svg file with <use href> would need neither benefit.
// The """...""" strings are raw string literals: no escaping needed for the double quotes inside the SVG.
public static class Icons
{
    private static readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal)
    {
        ["home"] = """<path d="M3 10.5 12 3l9 7.5"/><path d="M5 9.5V21h14V9.5"/>""",
        ["tracker"] = """<path d="m3 7 2 2 4-4"/><path d="m3 17 2 2 4-4"/><path d="M13 7h8"/><path d="M13 17h8"/>""",
        ["validator"] = """<path d="M12 3 4 6v6c0 5 3.5 8 8 9 4.5-1 8-4 8-9V6z"/><path d="m9 12 2 2 4-4"/>""",
        ["normalizer"] = """<path d="M3 17 7 7l4 10"/><path d="M4.5 13.5h5"/><circle cx="17" cy="14" r="3"/><path d="M20 11v6"/>""",
        ["minifier"] = """<path d="M4 14h6v6"/><path d="M20 10h-6V4"/><path d="m14 10 7-7"/><path d="m3 21 7-7"/>""",
        ["base64"] = """<rect x="14" y="14" width="4" height="6" rx="2"/><rect x="6" y="4" width="4" height="6" rx="2"/><path d="M6 20h4"/><path d="M14 10h4"/><path d="M6 14h2v6"/><path d="M14 4h2v6"/>""",
        ["uuid"] = """<path d="M4 9h16"/><path d="M4 15h16"/><path d="M10 3 8 21"/><path d="m16 3-2 18"/>""",
        ["regex"] = """<path d="M17 3v10"/><path d="m12.67 5.5 8.66 5"/><path d="m12.67 10.5 8.66-5"/><rect x="3" y="15" width="6" height="6" rx="2"/>""",
        ["diff"] = """<path d="M8 3v10"/><path d="M3 8h10"/><path d="M14 18h7"/><rect x="2" y="2" width="20" height="20" rx="3" opacity=".35"/>""",
        ["viewer"] = """<path d="M21 12h-8"/><path d="M21 6H8"/><path d="M21 18h-8"/><path d="M3 6v4c0 1.1.9 2 2 2h3"/><path d="M3 10v6c0 1.1.9 2 2 2h3"/>""",
        ["mermaid"] = """<rect x="3" y="3" width="8" height="6" rx="1.5"/><rect x="13" y="15" width="8" height="6" rx="1.5"/><path d="M7 9v4a2 2 0 0 0 2 2h4"/>""",
        ["braces"] = """<path d="M8 3H7a2 2 0 0 0-2 2v5a2 2 0 0 1-2 2 2 2 0 0 1 2 2v5a2 2 0 0 0 2 2h1"/><path d="M16 21h1a2 2 0 0 0 2-2v-5a2 2 0 0 1 2-2 2 2 0 0 1-2-2V5a2 2 0 0 0-2-2h-1"/>""",
        ["settings"] = """<path d="M4 6h9"/><path d="M19 6h1"/><circle cx="16" cy="6" r="2.5"/><path d="M4 12h1"/><path d="M11 12h9"/><circle cx="8" cy="12" r="2.5"/><path d="M4 18h11"/><circle cx="18" cy="18" r="2.5"/>""",
        ["search"] = """<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5"/>""",
        ["sun"] = """<circle cx="12" cy="12" r="4"/><path d="M12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"/>""",
        ["moon"] = """<path d="M20 14.5A8 8 0 1 1 9.5 4a6.5 6.5 0 0 0 10.5 10.5z"/>""",
        ["keyboard"] = """<rect x="2" y="6" width="20" height="12" rx="2"/><path d="M6 10h.01M10 10h.01M14 10h.01M18 10h.01M7 14h10"/>""",
        ["command"] = """<path d="M15 6v12a3 3 0 1 0 3-3H6a3 3 0 1 0 3 3V6a3 3 0 1 0-3 3h12a3 3 0 1 0-3-3"/>""",
        ["mic"] = """<rect x="9" y="2" width="6" height="12" rx="3"/><path d="M5 11a7 7 0 0 0 14 0"/><path d="M12 18v4"/>""",
        ["send"] = """<path d="M5 12h14"/><path d="m13 6 6 6-6 6"/>""",
        ["undo"] = """<path d="M9 14 4 9l5-5"/><path d="M4 9h11a5 5 0 0 1 0 10h-3"/>""",
        ["copy"] = """<rect x="8" y="8" width="13" height="13" rx="2"/><path d="M16 8V5a2 2 0 0 0-2-2H5a2 2 0 0 0-2 2v9a2 2 0 0 0 2 2h3"/>""",
        ["upload"] = """<path d="M12 15V3"/><path d="m7 8 5-5 5 5"/><path d="M4 15v4a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-4"/>""",
        ["download"] = """<path d="M12 3v12"/><path d="m7 10 5 5 5-5"/><path d="M4 15v4a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2v-4"/>""",
        ["clipboard"] = """<rect x="8" y="2" width="8" height="4" rx="1"/><path d="M16 4h2a2 2 0 0 1 2 2v14a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2V6a2 2 0 0 1 2-2h2"/>""",
        ["trash"] = """<path d="M3 6h18"/><path d="M8 6V4h8v2"/><path d="M19 6l-1 14a2 2 0 0 1-2 2H8a2 2 0 0 1-2-2L5 6"/>""",
        ["x"] = """<path d="M18 6 6 18M6 6l12 12"/>""",
        ["chevron-down"] = """<path d="m6 9 6 6 6-6"/>""",
        ["chevron-right"] = """<path d="m9 6 6 6-6 6"/>""",
        ["chevron-up"] = """<path d="m6 15 6-6 6 6"/>""",
        ["chevron-left"] = """<path d="m15 6-6 6 6 6"/>""",
        ["plus"] = """<path d="M12 5v14M5 12h14"/>""",
        ["alert"] = """<path d="M12 3 2 20h20z"/><path d="M12 10v4M12 17h.01"/>""",
        ["alert-circle"] = """<circle cx="12" cy="12" r="9"/><path d="M12 8v4M12 16h.01"/>""",
        ["info"] = """<circle cx="12" cy="12" r="9"/><path d="M12 11v5M12 8h.01"/>""",
        ["check"] = """<path d="M20 6 9 17l-5-5"/>""",
        ["check-circle"] = """<circle cx="12" cy="12" r="9"/><path d="m8 12 3 3 5-6"/>""",
        ["circle"] = """<circle cx="12" cy="12" r="9"/>""",
        ["circle-dot"] = """<circle cx="12" cy="12" r="9"/><circle cx="12" cy="12" r="3"/>""",
        ["circle-slash"] = """<circle cx="12" cy="12" r="9"/><path d="m6 6 12 12"/>""",
        ["refresh"] = """<path d="M21 12a9 9 0 1 1-3-6.7L21 8"/><path d="M21 3v5h-5"/>""",
        ["swap"] = """<path d="m16 3 4 4-4 4"/><path d="M20 7H4"/><path d="m8 21-4-4 4-4"/><path d="M4 17h16"/>""",
        ["arrow-up"] = """<path d="M12 19V5M5 12l7-7 7 7"/>""",
        ["arrow-down"] = """<path d="M12 5v14M19 12l-7 7-7-7"/>""",
        ["arrow-right"] = """<path d="M5 12h14M13 6l6 6-6 6"/>""",
        ["zoom-in"] = """<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5M11 8v6M8 11h6"/>""",
        ["zoom-out"] = """<circle cx="11" cy="11" r="7"/><path d="m20 20-3.5-3.5M8 11h6"/>""",
        ["fit"] = """<path d="M8 3H5a2 2 0 0 0-2 2v3M21 8V5a2 2 0 0 0-2-2h-3M3 16v3a2 2 0 0 0 2 2h3M16 21h3a2 2 0 0 0 2-2v-3"/>""",
        ["file"] = """<path d="M14 3H6a2 2 0 0 0-2 2v14a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V9z"/><path d="M14 3v6h6"/>""",
        ["image"] = """<rect x="3" y="3" width="18" height="18" rx="2"/><circle cx="9" cy="9" r="2"/><path d="m21 15-5-5L5 21"/>""",
        ["sparkles"] = """<path d="M12 3l1.8 4.7 4.7 1.8-4.7 1.8L12 16l-1.8-4.7L5.5 9.5l4.7-1.8z"/><path d="M19 15l.8 2.2 2.2.8-2.2.8L19 21l-.8-2.2L16 18l2.2-.8z"/>""",
        ["sidebar"] = """<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M9 4v16"/>""",
        ["menu"] = """<path d="M4 6h16M4 12h16M4 18h16"/>""",
        ["calendar"] = """<rect x="3" y="5" width="18" height="16" rx="2"/><path d="M3 10h18M8 3v4M16 3v4"/>""",
        ["clock"] = """<circle cx="12" cy="12" r="9"/><path d="M12 7v5l3 2"/>""",
        ["history"] = """<path d="M3 12a9 9 0 1 0 3-6.7L3 8"/><path d="M3 3v5h5"/><path d="M12 7v5l3 2"/>""",
        ["ticket"] = """<path d="M3 8a2 2 0 0 0 2-2h14a2 2 0 0 0 2 2v2a2 2 0 0 0 0 4v2a2 2 0 0 0-2 2H5a2 2 0 0 0-2-2v-2a2 2 0 0 0 0-4z"/><path d="M13 6v2M13 11v2M13 16v2"/>""",
        ["note"] = """<path d="M5 3h10l4 4v14H5z"/><path d="M9 9h6M9 13h6M9 17h4"/>""",
        ["grip"] = """<circle cx="9" cy="6" r="1"/><circle cx="15" cy="6" r="1"/><circle cx="9" cy="12" r="1"/><circle cx="15" cy="12" r="1"/><circle cx="9" cy="18" r="1"/><circle cx="15" cy="18" r="1"/>""",
        ["more"] = """<circle cx="5" cy="12" r="1"/><circle cx="12" cy="12" r="1"/><circle cx="19" cy="12" r="1"/>""",
        ["eye"] = """<path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/>""",
        ["eye-off"] = """<path d="M10.6 5.1A10 10 0 0 1 12 5c6.5 0 10 7 10 7a17 17 0 0 1-2.6 3.5"/><path d="M6.6 6.6C3.9 8.4 2 12 2 12s3.5 7 10 7a9.7 9.7 0 0 0 5.4-1.6"/><path d="M9.9 9.9a3 3 0 0 0 4.2 4.2"/><path d="m3 3 18 18"/>""",
        ["link"] = """<path d="M10 13a5 5 0 0 0 7.5.5l3-3a5 5 0 0 0-7-7l-1.7 1.7"/><path d="M14 11a5 5 0 0 0-7.5-.5l-3 3a5 5 0 0 0 7 7l1.7-1.7"/>""",
        ["external"] = """<path d="M15 3h6v6"/><path d="M10 14 21 3"/><path d="M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6"/>""",
        ["play"] = """<path d="m7 4 13 8-13 8z"/>""",
        ["stop"] = """<rect x="6" y="6" width="12" height="12" rx="2"/>""",
        ["sort"] = """<path d="M3 6h11M3 12h8M3 18h5"/><path d="M18 6v12"/><path d="m15 15 3 3 3-3"/>""",
        ["filter"] = """<path d="M3 5h18l-7 8v6l-4 2v-8z"/>""",
        ["wrap"] = """<path d="M3 6h18"/><path d="M3 12h15a3 3 0 0 1 0 6h-4"/><path d="m16 16-2 2 2 2"/><path d="M3 18h7"/>""",
        ["fold"] = """<path d="m7 15 5 5 5-5M7 9l5-5 5 5"/>""",
        ["carry"] = """<path d="M4 4v7a4 4 0 0 0 4 4h12"/><path d="m15 10 5 5-5 5"/>""",
        ["bolt"] = """<path d="M13 2 4 14h7l-1 8 9-12h-7z"/>""",
        ["key"] = """<circle cx="7.5" cy="15.5" r="4.5"/><path d="m10.7 12.3 9.3-9.3M17 6l3 3M14 9l2 2"/>""",
        ["save"] = """<path d="M5 3h11l5 5v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2z"/><path d="M7 3v5h8M7 21v-7h10v7"/>""",
        ["edit"] = """<path d="M4 20h4L19 9l-4-4L4 16z"/><path d="m13.5 6.5 4 4"/>""",
        ["database"] = """<ellipse cx="12" cy="5" rx="8" ry="3"/><path d="M4 5v14c0 1.7 3.6 3 8 3s8-1.3 8-3V5"/><path d="M4 12c0 1.7 3.6 3 8 3s8-1.3 8-3"/>""",
        ["folder"] = """<path d="M3 6a2 2 0 0 1 2-2h4l2 2h8a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z"/>""",
        ["layers"] = """<path d="m12 3 9 5-9 5-9-5z"/><path d="m3 13 9 5 9-5"/>""",
        ["columns"] = """<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M12 4v16"/>""",
        ["rows"] = """<rect x="3" y="4" width="18" height="16" rx="2"/><path d="M3 12h18"/>""",
        ["lock"] = """<rect x="4" y="11" width="16" height="10" rx="2"/><path d="M8 11V7a4 4 0 0 1 8 0v4"/>""",
        ["hash"] = """<path d="M4 9h16"/><path d="M4 15h16"/><path d="M10 3 8 21"/><path d="m16 3-2 18"/>""",
        ["type"] = """<path d="M4 7V4h16v3"/><path d="M9 20h6"/><path d="M12 4v16"/>""",
        ["list"] = """<path d="M8 6h13M8 12h13M8 18h13M3 6h.01M3 12h.01M3 18h.01"/>""",
    };

    /// <summary>The SVG child elements for <paramref name="name"/>; unknown names fall back to a circle.</summary>
    public static string Paths(string? name) =>
        name is not null && _paths.TryGetValue(name, out var paths) ? paths : _paths["circle"];

    /// <summary>True when <paramref name="name"/> is a known icon (used by tests to check tool modules).</summary>
    public static bool Exists(string name) => _paths.ContainsKey(name);
}
