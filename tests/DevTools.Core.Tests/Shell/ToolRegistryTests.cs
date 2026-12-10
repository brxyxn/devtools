using DevTools.Core.Shell;

namespace DevTools.Core.Tests.Shell;

public class ToolRegistryTests
{
    // DEV NOTE: a test double built from a record; records can implement interfaces, so this one *is* an
    // IToolModule. `new FakeTool("a", "/a") { Actions = [...] }` is an object initializer: it sets the init-only
    // Actions property right after construction (TS: `{ ...defaults, actions: [...] }`).
    private sealed record FakeTool(string Id, string Route, int Order = 0, string Group = "Text") : IToolModule
    {
        public string Title => Id;
        public string Description => $"{Id} tool";
        public string Icon => "circle";
        public IReadOnlyList<ToolAction> Actions { get; init; } = [];
        public IReadOnlyList<ShortcutGroup> Shortcuts => [];
    }

    [Fact]
    public void Sorts_by_order_then_title()
    {
        var registry = new ToolRegistry([new FakeTool("b", "/b", Order: 1), new FakeTool("c", "/c", Order: 0), new FakeTool("a", "/a", Order: 1)]);

        Assert.Equal(["c", "a", "b"], registry.Tools.Select(t => t.Id));
    }

    [Fact]
    public void Groups_keep_the_order_of_their_first_tool()
    {
        var registry = new ToolRegistry([new FakeTool("x", "/x", 0, "JSON"), new FakeTool("y", "/y", 1, "Text"), new FakeTool("z", "/z", 2, "JSON")]);

        Assert.Equal(["JSON", "Text"], registry.Groups.Select(g => g.Key));
        Assert.Equal(["x", "z"], registry.Groups[0].Select(t => t.Id));
    }

    [Fact]
    public void Rejects_duplicate_ids_and_routes()
    {
        Assert.Throws<InvalidOperationException>(() => new ToolRegistry([new FakeTool("a", "/a"), new FakeTool("a", "/b")]).Tools);
        Assert.Throws<InvalidOperationException>(() => new ToolRegistry([new FakeTool("a", "/x"), new FakeTool("b", "/X/")]).Tools);
    }

    [Theory]
    [InlineData("Mod+K")]          // palette
    [InlineData("Shift+Mod+L")]    // theme, written in another order
    [InlineData("Alt+3")]          // tool jump
    [InlineData("F1")]             // shortcut help
    public void Rejects_tool_shortcuts_that_clash_with_global_ones(string keys)
    {
        var tool = new FakeTool("a", "/a") { Actions = [new ToolAction("x", "X", null, new KeyChord(keys))] };

        var ex = Assert.Throws<InvalidOperationException>(() => new ToolRegistry([tool]).Tools);
        Assert.Contains("global shortcut", ex.Message);
    }

    [Fact]
    public void Rejects_the_same_shortcut_twice_in_one_tool()
    {
        var tool = new FakeTool("a", "/a") { Actions = [new ToolAction("x", "X", null, new KeyChord("Mod+J")), new ToolAction("y", "Y", null, new KeyChord("Mod+J"))] };

        Assert.Throws<InvalidOperationException>(() => new ToolRegistry([tool]).Tools);
    }

    [Fact]
    public void Rejects_desktop_keys_that_clash_with_another_action_or_a_global_shortcut()
    {
        // v1.14.0: Ctrl+N is bound only in the desktop window, but it is checked as if it always were.
        var twice = new FakeTool("a", "/a") { Actions = [new ToolAction("x", "X", null, new KeyChord("Mod+N")), new ToolAction("y", "Y", null, new KeyChord("Alt+N"), DesktopKeys: new KeyChord("Mod+N"))] };
        var global = new FakeTool("b", "/b") { Actions = [new ToolAction("x", "X", null, new KeyChord("Alt+N"), DesktopKeys: new KeyChord("Mod+K"))] };

        Assert.Throws<InvalidOperationException>(() => new ToolRegistry([twice]).Tools);
        Assert.Throws<InvalidOperationException>(() => new ToolRegistry([global]).Tools);
    }

    [Fact]
    public void Jump_keys_go_to_the_first_ten_tools_in_order()
    {
        var registry = new ToolRegistry(Enumerable.Range(0, 11).Select(i => new FakeTool($"t{i:00}", $"/t{i}", Order: i)));

        Assert.Equal(new KeyChord("Alt+1"), registry.JumpKeys(registry.Tools[0]));
        Assert.Equal(new KeyChord("Alt+0"), registry.JumpKeys(registry.Tools[9]));
        Assert.Null(registry.JumpKeys(registry.Tools[10]));
    }

    [Theory]
    [InlineData("tools/diff")]
    [InlineData("/tools/diff/")]
    [InlineData("tools/diff?left=1")]
    public void FindByPath_matches_the_route(string path)
    {
        var registry = new ToolRegistry([new FakeTool("diff", "/tools/diff")]);

        Assert.Equal("diff", registry.FindByPath(path)?.Id);
    }

    [Fact]
    public void Global_shortcuts_do_not_clash_with_each_other()
    {
        foreach (var platform in Enum.GetValues<KeyPlatform>())
        {
            var combos = GlobalActions.All.Where(a => a.Keys is not null).SelectMany(a => a.Keys!.Combos(platform)).ToList();
            Assert.Equal(combos.Count, combos.Distinct().Count());
        }
    }
}
