using System.Text.Json.Serialization;

namespace DevTools.Core.Base64;

/// <summary>The tool's fixed limits, in one place for the page, the browser module and the tests.</summary>
public static class Base64Limits
{
    /// <summary>Largest file opened or dropped, and largest input converted.</summary>
    public const long MaxFileBytes = 50L * 1024 * 1024;

    /// <summary>Largest input text kept for the next session.</summary>
    public const int MaxPersistedInputBytes = 1024 * 1024;

    /// <summary>The input editor folds Base64 longer than this many lines …</summary>
    public const int FoldLines = 2000;

    /// <summary>… or bigger than this; long text outputs are cut at the same size.</summary>
    public const int FoldChars = 512 * 1024;
}

/// <summary>The saved input (tool state key <c>input</c>).</summary>
/// <param name="Text">The editor text; empty when it was too large to keep or the input was a binary file.</param>
/// <param name="SourceName">File name, or null for typed or pasted text.</param>
/// <param name="SkippedBytes">Size of an input that was not kept, for "last input (12.3 MB) was too large to keep".</param>
// DEV NOTE: `[property: JsonPropertyName("text")]` is a Go struct tag (`json:"text"`) on a positional record: the
// `property:` target puts the attribute on the generated property rather than on the constructor parameter.
public sealed record Base64Input(
    [property: JsonPropertyName("text")] string Text,
    [property: JsonPropertyName("sourceName")] string? SourceName = null,
    [property: JsonPropertyName("skippedBytes")] long SkippedBytes = 0);

/// <summary>The saved options (tool state key <c>options</c>), in the spec's wire format.</summary>
/// <param name="Mode"><c>encode</c> or <c>decode</c>.</param>
/// <param name="Kind"><c>text</c>, <c>file</c> or <c>image</c>.</param>
/// <param name="Base64Url">Encode with <c>- _</c> and no padding.</param>
/// <param name="TextEncoding"><c>utf-8</c>, <c>utf-16le</c> or <c>latin-1</c>.</param>
/// <param name="Wrap76">Break encoded output every 76 characters.</param>
/// <param name="OutputView"><c>preview</c>, <c>hex</c> or <c>text</c>.</param>
/// <param name="FileName">The download name without its extension.</param>
public sealed record Base64Options(
    [property: JsonPropertyName("mode")] string Mode = "encode",
    [property: JsonPropertyName("kind")] string Kind = "text",
    [property: JsonPropertyName("base64Url")] bool Base64Url = false,
    [property: JsonPropertyName("textEncoding")] string TextEncoding = "utf-8",
    [property: JsonPropertyName("wrap76")] bool Wrap76 = false,
    [property: JsonPropertyName("outputView")] string OutputView = "preview",
    [property: JsonPropertyName("fileName")] string FileName = Base64Options.DefaultFileName)
{
    public const string DefaultFileName = "decoded";

    // Unknown values (an older or hand-edited database) fall back to the defaults.
    [JsonIgnore]
    public Base64Mode ModeValue => Mode == "decode" ? Base64Mode.Decode : Base64Mode.Encode;

    [JsonIgnore]
    public Base64Kind KindValue => Kind switch
    {
        "file" => Base64Kind.File,
        "image" => Base64Kind.Image,
        _ => Base64Kind.Text,
    };

    [JsonIgnore]
    public TextEncodingKind TextEncodingValue => TextEncoding switch
    {
        "utf-16le" => TextEncodingKind.Utf16Le,
        "latin-1" => TextEncodingKind.Latin1,
        _ => TextEncodingKind.Utf8,
    };

    [JsonIgnore]
    public OutputView OutputViewValue => OutputView switch
    {
        "hex" => Base64.OutputView.Hex,
        "text" => Base64.OutputView.Text,
        _ => Base64.OutputView.Preview,
    };

    public static Base64Options From(Base64Mode mode, Base64Kind kind, bool base64Url, TextEncodingKind encoding, bool wrap76, OutputView view, string fileName) => new(
        mode == Base64Mode.Decode ? "decode" : "encode",
        kind switch
        {
            Base64Kind.File => "file",
            Base64Kind.Image => "image",
            _ => "text",
        },
        base64Url,
        encoding switch
        {
            TextEncodingKind.Utf16Le => "utf-16le",
            TextEncodingKind.Latin1 => "latin-1",
            _ => "utf-8",
        },
        wrap76,
        view switch
        {
            Base64.OutputView.Hex => "hex",
            Base64.OutputView.Text => "text",
            _ => "preview",
        },
        string.IsNullOrWhiteSpace(fileName) ? DefaultFileName : fileName);
}
