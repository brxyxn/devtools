namespace DevTools.UI.Editor;

/// <summary>
/// Keeps one editor's text in step with its <c>Value</c> parameter without echo loops.
/// </summary>
/// <remarks>
/// Two facts are tracked: the last <c>Value</c> the parent passed, and the text the browser editor holds. The
/// parameter is pushed to the browser only when the <em>parameter itself</em> changed. Comparing it with the
/// editor text instead would break one-way binding: a parent that passes <c>Value</c> but ignores
/// <c>ValueChanged</c> keeps passing the old text, and every re-render would wipe what the user typed.
/// </remarks>
// DEV NOTE: React has the same trap with "controlled" inputs; this is the usual fix, kept outside the component so
// it can be unit tested without a browser.
public sealed class EditorText
{
    private string? _lastParameter;

    /// <summary>The text the browser editor holds, as far as .NET knows.</summary>
    public string Current { get; private set; } = "";

    /// <summary>Text to create the editor with; remembers it as both parameter and editor text.</summary>
    public string Start(string? parameter)
    {
        _lastParameter = parameter;
        Current = parameter ?? "";
        return Current;
    }

    /// <summary>Returns the text to send to the browser, or null when there is nothing to send.</summary>
    public string? Push(string? parameter)
    {
        if (parameter == _lastParameter)
        {
            return null;
        }

        _lastParameter = parameter;
        var text = parameter ?? "";
        if (text == Current)
        {
            return null;
        }

        Current = text;
        return text;
    }

    /// <summary>The user edited the text in the browser.</summary>
    public void FromEditor(string text) => Current = text;
}
