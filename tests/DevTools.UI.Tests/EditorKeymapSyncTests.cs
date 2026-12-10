using System.Text.RegularExpressions;
using DevTools.Core.Shell;

namespace DevTools.UI.Tests;

/// <summary>
/// The editor keymap is written twice: bound in Scripts/keymap.js (Monaco) and listed in EditorKeymap.cs (shortcut
/// help). This test fails when they drift apart, so the help never shows an editor shortcut that does not work.
/// </summary>
public partial class EditorKeymapSyncTests
{
    // { label: 'Delete line', win: 'Mod+Y', mac: 'Mod+Backspace', command: ... }
    [GeneratedRegex(@"\{\s*label:\s*'(?<label>[^']+)',\s*win:\s*'(?<win>[^']+)'(?:,\s*mac:\s*'(?<mac>[^']+)')?")]
    private static partial Regex KeymapRow();

    [Fact]
    public void Shortcut_help_and_keymap_js_list_the_same_keys()
    {
        var rows = KeymapRow().Matches(File.ReadAllText(KeymapJsPath())).ToList();
        Assert.NotEmpty(rows);
        var jsWin = rows.Select(r => r.Groups["win"].Value).Order().ToList();
        var jsMac = rows.Select(r => r.Groups["mac"].Success ? r.Groups["mac"].Value : r.Groups["win"].Value).Order().ToList();

        // Help rows may combine two bindings: "Mod+- / Mod+=".
        var helpWin = EditorKeymap.Group.Rows.SelectMany(r => Split(r.Keys.Windows)).Order().ToList();
        var helpMac = EditorKeymap.Group.Rows.SelectMany(r => Split(r.Keys.Mac ?? r.Keys.Windows)).Order().ToList();

        Assert.Equal(helpWin, jsWin);
        Assert.Equal(helpMac, jsMac);
    }

    private static IEnumerable<string> Split(string chords) => chords.Split(" / ", StringSplitOptions.TrimEntries);

    // Walks up from bin/Debug/net10.0 to the repository root.
    private static string KeymapJsPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "src", "DevTools.UI", "Scripts", "keymap.js");
            if (File.Exists(path))
            {
                return path;
            }
        }

        throw new FileNotFoundException("src/DevTools.UI/Scripts/keymap.js not found above " + AppContext.BaseDirectory);
    }
}
