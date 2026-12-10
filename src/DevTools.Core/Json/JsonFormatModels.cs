namespace DevTools.Core.Json;

/// <summary>Minify (one line, no whitespace) or pretty-print (one member per line).</summary>
public enum JsonLayout
{
    Minify,
    Pretty,
}

/// <summary>The indent unit for <see cref="JsonLayout.Pretty"/>.</summary>
public enum IndentStyle
{
    TwoSpaces,
    FourSpaces,
    Tab,
}

/// <summary>What <see cref="JsonFormatter.Format(string, JsonFormatOptions, CancellationToken)"/> writes.</summary>
/// <param name="Layout">Minify (default) or pretty-print.</param>
/// <param name="Indent">Indent unit for pretty-print; ignored when minifying.</param>
/// <param name="SortKeys">Sort object members by decoded key (ordinal, stable, recursive). Arrays keep their order.</param>
/// <param name="StripJsonc">Accept JSONC input (comments, trailing commas) and drop both from the output.</param>
public sealed record JsonFormatOptions(
    JsonLayout Layout = JsonLayout.Minify,
    IndentStyle Indent = IndentStyle.TwoSpaces,
    bool SortKeys = false,
    bool StripJsonc = false)
{
    /// <summary>The indent as text: two or four spaces, or a tab.</summary>
    public string IndentUnit => Indent switch
    {
        IndentStyle.FourSpaces => "    ",
        IndentStyle.Tab => "\t",
        _ => "  ",
    };
}

/// <summary>JSONC found in an input that is not strict JSON: how many comments and trailing commas it has.</summary>
public sealed record JsoncReport(int Comments, int TrailingCommas)
{
    /// <summary>"2 comments and 1 trailing comma", "1 comment", "3 trailing commas".</summary>
    public string Describe()
    {
        var comments = Comments == 1 ? "1 comment" : $"{Comments} comments";
        var commas = TrailingCommas == 1 ? "1 trailing comma" : $"{TrailingCommas} trailing commas";
        return (Comments, TrailingCommas) switch
        {
            ( > 0, > 0) => $"{comments} and {commas}",
            ( > 0, _) => comments,
            _ => commas,
        };
    }
}

/// <summary>Size before and after: UTF-8 bytes and lines as an editor counts them.</summary>
public sealed record SizeStats(long InputBytes, long OutputBytes, int InputLines, int OutputLines)
{
    /// <summary>(out − in) / in × 100; 0 for an empty input. −42.7 means the output is 42.7 % smaller.</summary>
    public double ChangePercent => InputBytes == 0 ? 0 : (OutputBytes - InputBytes) * 100.0 / InputBytes;
}

/// <summary>
/// The outcome of a format run. Valid input: <see cref="Output"/> and <see cref="Sizes"/> are set. Invalid input:
/// <see cref="Error"/> is set, plus <see cref="Jsonc"/> when the text would parse as JSONC. An empty (whitespace-only)
/// input sets neither.
/// </summary>
public sealed record JsonFormatResult(string? Output, SizeStats? Sizes, JsonSyntaxError? Error, JsoncReport? Jsonc, TimeSpan Elapsed)
{
    public static readonly JsonFormatResult Empty = new(null, null, null, null, TimeSpan.Zero);

    public bool IsEmpty => Output is null && Error is null;
}
