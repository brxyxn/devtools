namespace DevTools.Core.Shell;

/// <summary>
/// All registered tools, sorted and checked once at startup. The shell reads tools only from here.
/// </summary>
// DEV NOTE: this is a "primary constructor" (C# 12): the parameter list sits on the class line and the
// parameter is in scope for the whole class body — similar to a Go constructor func returning a struct, folded
// into the type. The DI container sees the constructor and passes every registered IToolModule as `modules`
// (an IEnumerable<T> parameter means "all registrations of T").
public sealed class ToolRegistry(IEnumerable<IToolModule> modules)
{
    /// <summary>Tools in display order: <see cref="IToolModule.Order"/>, then title.</summary>
    public IReadOnlyList<IToolModule> Tools { get; } = Validate(modules.OrderBy(t => t.Order).ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList());

    /// <summary>Sidebar groups in order of their first tool.</summary>
    public IReadOnlyList<IGrouping<string, IToolModule>> Groups => Tools.GroupBy(t => t.Group).ToList();

    /// <summary>The tool whose route matches <paramref name="path"/> (a path relative to the app base, with or without a leading slash).</summary>
    public IToolModule? FindByPath(string path)
    {
        var normalised = "/" + path.Split('?', '#')[0].Trim('/');
        return Tools.FirstOrDefault(t => string.Equals(t.Route.TrimEnd('/'), normalised, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The Alt+digit jump for a tool, or null when it is not among the first ten.</summary>
    public KeyChord? JumpKeys(IToolModule tool) => GlobalActions.JumpKeys(IndexOf(tool));

    private int IndexOf(IToolModule tool)
    {
        for (var i = 0; i < Tools.Count; i++)
        {
            if (ReferenceEquals(Tools[i], tool))
            {
                return i;
            }
        }

        return -1;
    }

    // Fail fast at startup (first resolve) rather than show a broken sidebar or a shortcut that does two things.
    private static List<IToolModule> Validate(List<IToolModule> tools)
    {
        Unique(tools, t => t.Id, "Id");
        Unique(tools, t => t.Route.TrimEnd('/').ToLowerInvariant(), "Route");

        var reserved = ReservedCombos();
        foreach (var tool in tools)
        {
            Unique(tool.Actions, a => a.Id, $"action Id in tool '{tool.Id}'");
            foreach (var platform in Enum.GetValues<KeyPlatform>())
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                // Checked with the desktop window's extra keys too (v1.14.0): Ctrl+N must not clash there either.
                foreach (var action in tool.Actions)
                {
                    foreach (var combo in action.BoundKeys(desktopKeyboard: true).SelectMany(k => k.Combos(platform)))
                    {
                        if (reserved[platform].Contains(combo))
                        {
                            throw new InvalidOperationException($"Tool '{tool.Id}' action '{action.Id}' uses {combo} on {platform}, which is a global shortcut.");
                        }

                        if (!seen.Add(combo))
                        {
                            throw new InvalidOperationException($"Tool '{tool.Id}' binds {combo} twice on {platform}.");
                        }
                    }
                }
            }
        }

        return tools;
    }

    private static Dictionary<KeyPlatform, HashSet<string>> ReservedCombos() =>
        Enum.GetValues<KeyPlatform>().ToDictionary(
            p => p,
            p => GlobalActions.All.Where(a => a.Keys is not null).SelectMany(a => a.Keys!.Combos(p))
                .Concat(Enumerable.Range(0, 10).SelectMany(i => GlobalActions.JumpKeys(i)!.Combos(p)))
                .Concat(GlobalActions.Close.Combos(p))
                .ToHashSet(StringComparer.Ordinal));

    private static void Unique<T>(IEnumerable<T> items, Func<T, string> key, string what)
    {
        // DEV NOTE: LINQ (Language Integrated Query) — GroupBy/Where/Select are lazy iterator functions like
        // a TS array pipeline (`.filter().map()`), but they run only when enumerated (here by FirstOrDefault).
        var duplicate = items.GroupBy(key, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"Duplicate {what}: '{duplicate.Key}'.");
        }
    }
}
