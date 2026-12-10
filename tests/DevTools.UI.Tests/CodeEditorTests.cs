using Bunit;
using DevTools.Core.Shell;
using DevTools.UI.Editor;
using Microsoft.JSInterop;

namespace DevTools.UI.Tests;

/// <summary>
/// The C# half of the code editor against a faked codeEditor.js. Monaco itself (keymap, theme, undo) is checked in
/// the browser on the Home demo; these tests pin down what crosses the interop boundary.
/// </summary>
public class CodeEditorTests : ShellTestContext
{
    [Fact]
    public void Creates_monaco_with_the_value_language_font_size_and_platform()
    {
        Shell.Platform = KeyPlatform.Mac;
        Shell.SetEditorFontSize(15);

        Render<CodeEditor>(p => p.Add(e => e.Value, "{}").Add(e => e.Language, "json"));

        var options = EditorJs.Invocations["create"].Single().Arguments[2]!;
        Assert.Equal("mac", Prop(options, "platform"));
        Assert.Equal("{}", Prop(options, "value"));
        Assert.Equal("json", Prop(options, "language"));
        Assert.Equal(15, Prop(options, "fontSize"));
    }

    [Fact]
    public async Task An_edit_in_the_browser_raises_ValueChanged()
    {
        string? received = null;
        var cut = Render<CodeEditor>(p => p.Add(e => e.Value, "a").Add(e => e.ValueChanged, v => received = v));

        await cut.InvokeAsync(() => Callbacks().OnEditorChanged(7, "ab", 2));

        Assert.Equal("ab", received);
    }

    [Fact]
    public async Task A_new_Value_from_the_parent_is_sent_but_the_echo_of_an_edit_is_not()
    {
        var cut = Render<CodeEditor>(p => p.Add(e => e.Value, "a"));

        await cut.InvokeAsync(() => Callbacks().OnEditorChanged(7, "ab", 2));
        cut.Render(p => p.Add(e => e.Value, "ab")); // two-way binding hands the edit back
        Assert.Empty(EditorJs.Invocations["setValue"]);

        cut.Render(p => p.Add(e => e.Value, "reset"));
        Assert.Equal([7, "reset"], EditorJs.Invocations["setValue"].Single().Arguments);
    }

    [Fact]
    public void Follows_the_font_size_setting_until_a_size_is_given()
    {
        Render<CodeEditor>();

        Shell.SetEditorFontSize(16);

        Assert.Equal(16, Prop(EditorJs.Invocations["update"].Single().Arguments[1]!, "fontSize"));
    }

    [Fact]
    public void Markers_are_sent_once_and_only_when_they_change()
    {
        var markers = new List<EditorMarker> { new(3, 5, "Unexpected token", MarkerSeverity.Error) };
        var cut = Render<CodeEditor>(p => p.Add(e => e.Markers, markers));

        cut.Render(p => p.Add(e => e.Markers, [new EditorMarker(3, 5, "Unexpected token")])); // equal values
        Assert.Single(EditorJs.Invocations["setMarkers"]);

        cut.Render(p => p.Add(e => e.Markers, []));
        Assert.Equal(2, EditorJs.Invocations["setMarkers"].Count);
    }

    [Fact]
    public async Task Disposing_releases_the_browser_editor()
    {
        Render<CodeEditor>();

        await DisposeComponentsAsync();

        Assert.Equal(7, EditorJs.Invocations["dispose"].Single().Arguments[0]);
    }

    [Fact]
    public async Task Diff_editor_routes_each_side_to_its_own_callback()
    {
        EditorJs.Setup<DiffEditorIds>("createDiff", _ => true).SetResult(new DiffEditorIds(4, 2, 3));
        string? original = null, modified = null;
        var cut = Render<DiffEditor>(p => p
            .Add(e => e.Original, "a").Add(e => e.OriginalChanged, v => original = v)
            .Add(e => e.Modified, "b").Add(e => e.ModifiedChanged, v => modified = v));
        var callbacks = ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["createDiff"].Single().Arguments[1]!).Value;

        await cut.InvokeAsync(() => callbacks.OnEditorChanged(3, "b2", 2));
        await cut.InvokeAsync(() => callbacks.OnEditorChanged(2, "a2", 2));

        Assert.Equal(("a2", "b2"), (original, modified));
        cut.Render(p => p.Add(e => e.Modified, "new"));
        Assert.Equal([3, "new"], EditorJs.Invocations["setValue"].Single().Arguments);
    }

    private EditorCallbacks Callbacks() =>
        ((DotNetObjectReference<EditorCallbacks>)EditorJs.Invocations["create"].Single().Arguments[1]!).Value;

    // The options are anonymous objects (serialised to JSON for JS); read a property by name.
    private static object? Prop(object options, string name) => options.GetType().GetProperty(name)!.GetValue(options);
}
