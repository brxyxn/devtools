using System.Text;

namespace DevTools.Core.JsonNormalizer;

/// <summary>
/// Splits a property name into words and joins them again in PascalCase, camelCase or snake_case.
/// </summary>
/// <remarks>
/// Word boundaries: <c>_</c>, <c>-</c>, <c>.</c> and space (dropped); lower → Upper (<c>userId</c> → user|Id);
/// acronym → word (<c>HTTPSRedirect</c> → HTTPS|Redirect: the last capital of a run starts the next word). Digits stay
/// with the word before them (<c>address2Line</c> → address2|Line). A leading run of <c>_</c>, <c>$</c> or <c>@</c>
/// is a prefix, kept as is (<c>_links</c>, <c>$schema</c>). Keys without letters (<c>"123"</c>, <c>""</c>) never change.
/// All casing is culture-invariant: under tr-TR, <c>"id".ToUpper()</c> would give <c>İD</c> (dotted capital I).
/// </remarks>
public static class KeyCaseConverter
{
    /// <summary>
    /// The words of <paramref name="key"/>, as typed (no case change). The prefix (<c>_</c>, <c>$</c>, <c>@</c> at the
    /// start) and the separators are not words and are left out.
    /// </summary>
    public static IReadOnlyList<string> SplitWords(string key) => Split(key).Words;

    /// <summary>
    /// <paramref name="key"/> in <paramref name="target"/> case. With <see cref="AcronymStyle.Preserve"/>, an all-caps
    /// word (<c>ID</c>, <c>URL</c>) keeps its capitals, except as the first word of camelCase.
    /// </summary>
    public static string Convert(string key, KeyCase target, AcronymStyle acronyms)
    {
        if (!HasLetter(key))
        {
            return key;
        }

        var (prefix, words) = Split(key);
        var sb = new StringBuilder(key.Length + 4).Append(prefix);
        for (var i = 0; i < words.Count; i++)
        {
            var word = words[i];
            var keep = acronyms == AcronymStyle.Preserve && IsAcronym(word) && !(target == KeyCase.Camel && i == 0);
            if (target == KeyCase.Snake)
            {
                if (i > 0)
                {
                    sb.Append('_');
                }

                sb.Append(keep ? word : word.ToLowerInvariant());
            }
            else if (keep)
            {
                sb.Append(word);
            }
            else if (target == KeyCase.Camel && i == 0)
            {
                sb.Append(word.ToLowerInvariant());
            }
            else
            {
                // DEV NOTE: ToUpperInvariant/ToLowerInvariant ignore the thread's culture — the same result on every
                // machine, like Go's strings.ToUpper (Go has no locale-aware casing at all unless you ask for it).
                sb.Append(char.ToUpperInvariant(word[0])).Append(word.AsSpan(1).ToString().ToLowerInvariant());
            }
        }

        return sb.ToString();
    }

    /// <summary>"PascalCase", "camelCase", "snake_case".</summary>
    public static string Label(KeyCase target) => target switch
    {
        KeyCase.Pascal => "PascalCase",
        KeyCase.Camel => "camelCase",
        _ => "snake_case",
    };

    // An acronym is a word of two or more letters, all capitals (digits allowed: SHA256).
    private static bool IsAcronym(string word)
    {
        var letters = 0;
        foreach (var c in word)
        {
            if (char.IsLetter(c))
            {
                if (!char.IsUpper(c))
                {
                    return false;
                }

                letters++;
            }
        }

        return letters >= 2;
    }

    private static bool HasLetter(string key)
    {
        foreach (var c in key)
        {
            if (char.IsLetter(c))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsSeparator(char c) => c is '_' or '-' or '.' or ' ';

    private static (string Prefix, List<string> Words) Split(string key)
    {
        var start = 0;
        while (start < key.Length && key[start] is '_' or '$' or '@')
        {
            start++;
        }

        var words = new List<string>();
        var wordStart = -1;
        for (var i = start; i < key.Length; i++)
        {
            var c = key[i];
            if (IsSeparator(c))
            {
                Flush(i);
                continue;
            }

            if (wordStart >= 0 && char.IsUpper(c))
            {
                var prev = key[i - 1];
                var next = i + 1 < key.Length ? key[i + 1] : '\0';
                // lower→Upper and digit→Upper start a word; so does the last capital of a run before a lower-case letter.
                if (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && char.IsLower(next)))
                {
                    Flush(i);
                }
            }

            if (wordStart < 0)
            {
                wordStart = i;
            }
        }

        Flush(key.Length);
        return (key[..start], words);

        void Flush(int end)
        {
            if (wordStart >= 0 && end > wordStart)
            {
                words.Add(key[wordStart..end]);
            }

            wordStart = -1;
        }
    }
}
