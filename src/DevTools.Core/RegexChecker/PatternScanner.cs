using System.Text.RegularExpressions;

namespace DevTools.Core.RegexChecker;

/// <summary>
/// A light structural scan of a .NET pattern: where groups open and close, skipping escapes, character classes
/// (including subtractions such as <c>[a-z-[aeiou]]</c>) and <c>(?#…)</c> comments. It is not a parser — the engine
/// decides what is valid — only enough to point at an unclosed group and find nested quantifiers.
/// </summary>
internal static partial class PatternScanner
{
    /// <summary>Every closed group as (index of '(', index of its ')'), in the order they close.</summary>
    public static List<(int Open, int Close)> Groups(string pattern) => Scan(pattern).Closed;

    /// <summary>The innermost '(' that is never closed, or null.</summary>
    public static int? LastUnclosedGroup(string pattern) => Scan(pattern).Open is { Count: > 0 } open ? open.Peek() : null;

    private static (List<(int Open, int Close)> Closed, Stack<int> Open) Scan(string pattern)
    {
        var closed = new List<(int, int)>();
        var open = new Stack<int>();
        for (var i = 0; i < pattern.Length; i++)
        {
            switch (pattern[i])
            {
                case '\\':
                    i++;
                    break;
                case '[':
                    i = ClassEnd(pattern, i);
                    break;
                case '(' when At(pattern, i + 1, "?#"):
                    var end = pattern.IndexOf(')', i);
                    i = end < 0 ? pattern.Length : end;
                    break;
                case '(':
                    open.Push(i);
                    break;
                case ')' when open.Count > 0:
                    closed.Add((open.Pop(), i));
                    break;
            }
        }

        return (closed, open);
    }

    /// <summary>The index of the ']' closing the class that starts at <paramref name="start"/> (or the last index).</summary>
    public static int ClassEnd(string pattern, int start)
    {
        var i = start + 1;
        if (i < pattern.Length && pattern[i] == '^')
        {
            i++;
        }

        if (i < pattern.Length && pattern[i] == ']')
        {
            i++; // a ']' first in the class is a literal
        }

        var depth = 1;
        for (; i < pattern.Length; i++)
        {
            switch (pattern[i])
            {
                case '\\':
                    i++;
                    break;
                case '[' when pattern[i - 1] == '-':
                    depth++; // class subtraction: [a-z-[aeiou]]
                    break;
                case ']':
                    if (--depth == 0)
                    {
                        return i;
                    }

                    break;
            }
        }

        return pattern.Length - 1;
    }

    /// <summary>
    /// The opening construct of the group at <paramref name="open"/>: <c>(</c>, <c>(?:</c>, <c>(?&lt;name&gt;</c>,
    /// <c>(?'name'</c>, <c>(?=</c>, <c>(?&lt;=</c>, <c>(?i:</c> …
    /// </summary>
    public static string GroupOpener(string pattern, int open)
    {
        if (!At(pattern, open + 1, "?"))
        {
            return "(";
        }

        var named = NamedOpener().Match(pattern, open);
        if (named.Success)
        {
            return named.Value;
        }

        var options = InlineOptionsOpener().Match(pattern, open);
        if (options.Success)
        {
            return options.Value;
        }

        foreach (var opener in (string[])["(?<=", "(?<!", "(?:", "(?=", "(?!", "(?>", "(?("])
        {
            if (At(pattern, open, opener))
            {
                return opener;
            }
        }

        return pattern.Substring(open, Math.Min(2, pattern.Length - open));
    }

    /// <summary>Where the body of a capturing or non-capturing group starts; null for lookarounds, atomic groups and conditionals.</summary>
    public static int? BodyStart(string pattern, int open)
    {
        var opener = GroupOpener(pattern, open);
        return opener switch
        {
            "(" or "(?:" => open + opener.Length,
            _ when opener.StartsWith("(?<", StringComparison.Ordinal) && opener.Length > 3 && opener[3] is not ('=' or '!') => open + opener.Length,
            _ when opener.StartsWith("(?'", StringComparison.Ordinal) => open + opener.Length,
            _ when opener.EndsWith(':') && opener != "(?:" => open + opener.Length, // (?i:…)
            _ => null,
        };
    }

    /// <summary><c>+</c>, <c>*</c> or <c>{n,}</c> (each optionally lazy) starting at <paramref name="at"/>, or null.</summary>
    public static string? UnboundedQuantifierAt(string pattern, int at)
    {
        if (at >= pattern.Length)
        {
            return null;
        }

        string? quantifier = pattern[at] switch
        {
            '+' or '*' => pattern[at].ToString(),
            '{' when OpenRange().Match(pattern, at) is { Success: true } m && m.Index == at => m.Value,
            _ => null,
        };
        if (quantifier is not null && At(pattern, at + quantifier.Length, "?"))
        {
            quantifier += "?";
        }

        return quantifier;
    }

    /// <summary>The unbounded quantifier that ends <paramref name="body"/> (not escaped), or null.</summary>
    public static string? TrailingUnboundedQuantifier(string body)
    {
        var lazy = body.EndsWith('?') && body.Length >= 2 && body[^2] is '+' or '*' or '}';
        var core = lazy ? body[..^1] : body;
        string? quantifier = null;
        if (core.Length >= 2 && core[^1] is '+' or '*')
        {
            quantifier = core[^1].ToString();
        }
        else if (OpenRangeAtEnd().Match(core) is { Success: true } m)
        {
            quantifier = m.Value;
        }

        if (quantifier is null || core.Length <= quantifier.Length || IsEscaped(core, core.Length - quantifier.Length))
        {
            return null;
        }

        return lazy ? quantifier + "?" : quantifier;
    }

    /// <summary>A '|' outside any group or class.</summary>
    public static bool HasTopLevelAlternation(string body)
    {
        var depth = 0;
        for (var i = 0; i < body.Length; i++)
        {
            switch (body[i])
            {
                case '\\':
                    i++;
                    break;
                case '[':
                    i = ClassEnd(body, i);
                    break;
                case '(':
                    depth++;
                    break;
                case ')':
                    depth--;
                    break;
                case '|' when depth == 0:
                    return true;
            }
        }

        return false;
    }

    /// <summary>One thing a quantifier applies to: a char, <c>.</c>, an escape, a class or a group.</summary>
    public static bool IsSingleAtom(string atom)
    {
        if (atom.Length == 0)
        {
            return false;
        }

        if (atom.Length == 1)
        {
            return !"()[]{}*+?|^$\\".Contains(atom[0]);
        }

        return atom[0] switch
        {
            '\\' => atom.Length == 2 || SingleEscape().IsMatch(atom),
            '[' => ClassEnd(atom, 0) == atom.Length - 1,
            '(' => Groups(atom).Any(g => g.Open == 0 && g.Close == atom.Length - 1),
            _ => false,
        };
    }

    // An odd number of backslashes before `index` escapes the char there.
    private static bool IsEscaped(string text, int index)
    {
        var slashes = 0;
        for (var i = index - 1; i >= 0 && text[i] == '\\'; i--)
        {
            slashes++;
        }

        return slashes % 2 == 1;
    }

    private static bool At(string text, int index, string value) =>
        index >= 0 && index + value.Length <= text.Length && string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

    // DEV NOTE: [GeneratedRegex] makes the compiler write the matching code at build time (a source generator),
    // so there is no parsing or compiling at run time — Go has no equivalent; `regexp.MustCompile` in a package var is
    // the nearest habit. The partial method is filled in by the generator.
    [GeneratedRegex(@"\G\(\?(?:<(?![=!])[^>]*>|'[^']*')")]
    private static partial Regex NamedOpener();

    [GeneratedRegex(@"\G\(\?[imnsx-]+:")]
    private static partial Regex InlineOptionsOpener();

    [GeneratedRegex(@"\G\{\d+,\}")]
    private static partial Regex OpenRange();

    [GeneratedRegex(@"\{\d+,\}$")]
    private static partial Regex OpenRangeAtEnd();

    [GeneratedRegex(@"^\\(?:[pP]\{[^}]+\}|u[0-9a-fA-F]{4}|x[0-9a-fA-F]{2}|c[A-Za-z])$")]
    private static partial Regex SingleEscape();
}
