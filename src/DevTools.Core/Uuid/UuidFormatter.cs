using System.Text;

namespace DevTools.Core.Uuid;

/// <summary>A UUID as written by <see cref="UuidFormatter.Parts"/>, split so the list can colour its parts.</summary>
/// <param name="Prefix">The wrap's opening text: "", "{", "\"" or "Guid.Parse(\"".</param>
/// <param name="Head">The first 12 hex digits (the v7 timestamp), with its hyphen: "01a23621-3b14".</param>
/// <param name="Separator">"-" or "" before the version digit.</param>
/// <param name="Version">The version digit.</param>
/// <param name="Tail">Everything after the version digit.</param>
/// <param name="Suffix">The wrap's closing text.</param>
public readonly record struct UuidParts(string Prefix, string Head, string Separator, char Version, string Tail, string Suffix);

/// <summary>Writes UUIDs in the chosen format, joins lists and names the download.</summary>
public static class UuidFormatter
{
    /// <summary>One UUID: <c>{01A236213B147C4E9A1F5D2E8B7C6A03}</c> for upper case, no hyphens, braces.</summary>
    public static string Format(Guid value, UuidFormat format)
    {
        var parts = Parts(value, format);
        return string.Concat(parts.Prefix, parts.Head, parts.Separator, parts.Version.ToString(), parts.Tail, parts.Suffix);
    }

    /// <summary>One UUID in pieces: what <see cref="Format"/> writes, split at the timestamp and version digit.</summary>
    public static UuidParts Parts(Guid value, UuidFormat format)
    {
        // "D" is 8-4-4-4-12 with hyphens, "N" the 32 digits alone; both lower case and in RFC byte order (Go's
        // uuid.String() is "D"). The version digit is at index 14 in "D" and 12 in "N".
        var s = value.ToString(format.Hyphens ? "D" : "N");
        if (format.Upper)
        {
            s = s.ToUpperInvariant();
        }

        var (prefix, suffix) = format.Wrap switch
        {
            UuidWrap.Braces => ("{", "}"),
            UuidWrap.Quoted => ("\"", "\""),
            UuidWrap.GuidParse => ("Guid.Parse(\"", "\")"),
            _ => ("", ""),
        };

        return format.Hyphens
            ? new UuidParts(prefix, s[..13], "-", s[14], s[15..], suffix)
            : new UuidParts(prefix, s[..12], "", s[12], s[13..], suffix);
    }

    /// <summary>
    /// The list as Copy all and Download write it. The wrap is applied to each item first; Comma + quotes and JSON
    /// array quote each item, except items the "…" wrap has already quoted.
    /// </summary>
    public static string Join(IEnumerable<Guid> values, UuidFormat format, CopySeparator separator)
    {
        var builder = new StringBuilder();
        if (separator == CopySeparator.JsonArray)
        {
            builder.Append('[');
        }

        var first = true;
        foreach (var value in values)
        {
            if (!first)
            {
                builder.Append(separator == CopySeparator.NewLine ? "\n" : ",");
            }

            first = false;
            var item = Format(value, format);
            if (separator is CopySeparator.CommaQuoted or CopySeparator.JsonArray && format.Wrap != UuidWrap.Quoted)
            {
                AppendQuoted(builder, item);
            }
            else
            {
                builder.Append(item);
            }
        }

        if (separator == CopySeparator.JsonArray)
        {
            builder.Append(']');
        }

        return builder.ToString();
    }

    // A string literal that is valid JSON, C#, JS and Go: only Guid.Parse("…") items contain a quote to escape.
    private static void AppendQuoted(StringBuilder builder, string item)
    {
        builder.Append('"');
        foreach (var c in item)
        {
            if (c is '"' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(c);
        }

        builder.Append('"');
    }

    /// <summary>The download name: <c>uuids-v7-25.txt</c>.</summary>
    public static string FileName(UuidVersion version, int count) => $"uuids-v{(int)version}-{count}.txt";
}
