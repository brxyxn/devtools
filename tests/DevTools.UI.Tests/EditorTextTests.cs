using DevTools.UI.Editor;

namespace DevTools.UI.Tests;

public class EditorTextTests
{
    [Fact]
    public void A_changed_parameter_is_pushed()
    {
        var text = new EditorText();
        text.Start("a");

        Assert.Equal("b", text.Push("b"));
        Assert.Equal("b", text.Current);
    }

    [Fact]
    public void The_echo_of_an_edit_is_not_pushed_back()
    {
        var text = new EditorText();
        text.Start("a");

        text.FromEditor("ab");

        Assert.Null(text.Push("ab"));
    }

    [Fact]
    public void One_way_binding_does_not_wipe_what_the_user_typed()
    {
        var text = new EditorText();
        text.Start("a");
        text.FromEditor("typed");

        // The parent re-renders with the Value it always passed, because it ignores ValueChanged.
        Assert.Null(text.Push("a"));
        Assert.Equal("typed", text.Current);
    }

    [Fact]
    public void Null_means_empty()
    {
        var text = new EditorText();

        Assert.Equal("", text.Start(null));
        Assert.Null(text.Push(null));
        Assert.Equal("x", text.Push("x"));
        Assert.Equal("", text.Push(null));
    }
}
