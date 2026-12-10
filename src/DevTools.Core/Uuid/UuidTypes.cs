namespace DevTools.Core.Uuid;

/// <summary>The versions the generator makes. v1 and v6 are only decoded.</summary>
public enum UuidVersion
{
    /// <summary>122 random bits: <c>Guid.NewGuid()</c>.</summary>
    V4 = 4,

    /// <summary>48-bit Unix milliseconds, then random bits: <c>Guid.CreateVersion7()</c>. Sorts by creation time.</summary>
    V7 = 7,
}

/// <summary>What goes around each UUID.</summary>
public enum UuidWrap
{
    None,

    /// <summary><c>{…}</c>, as the registry and COM write it.</summary>
    Braces,

    /// <summary><c>"…"</c>, for JSON and most languages.</summary>
    Quoted,

    /// <summary><c>Guid.Parse("…")</c>, for C#.</summary>
    GuidParse,
}

/// <summary>How Copy all and Download join the list.</summary>
public enum CopySeparator
{
    /// <summary>One per line.</summary>
    NewLine,

    /// <summary><c>a,b</c>.</summary>
    Comma,

    /// <summary><c>"a","b"</c>.</summary>
    CommaQuoted,

    /// <summary><c>["a","b"]</c>.</summary>
    JsonArray,
}

/// <summary>How a UUID is written: case, hyphens and wrap.</summary>
public sealed record UuidFormat(bool Upper = false, bool Hyphens = true, UuidWrap Wrap = UuidWrap.None);

/// <summary>The outcome of <see cref="UuidGenerator.Generate"/>.</summary>
// DEV NOTE: a closed union again (see Base64's DecodeResult): the private constructor means only the nested records
// can derive from it, so `switch` on the type covers every case. TypeScript: { kind: "ok" } | { kind: "outOfRange" }.
public abstract record GenerateResult
{
    private GenerateResult()
    {
    }

    /// <summary>The UUIDs; a v7 batch is in ascending order.</summary>
    public sealed record Ok(IReadOnlyList<Guid> Values) : GenerateResult;

    /// <summary>The count was outside 1–<see cref="UuidGenerator.MaxCount"/>; nothing was generated.</summary>
    public sealed record CountOutOfRange(int Requested) : GenerateResult;
}

/// <summary>The outcome of <see cref="UuidDecoder.Decode"/>.</summary>
public abstract record UuidDecodeResult
{
    private UuidDecodeResult()
    {
    }

    /// <summary>A valid UUID and what its bits say.</summary>
    /// <param name="Value">The UUID.</param>
    /// <param name="Version">Bits 48–51 (the 13th hex digit), 0–15.</param>
    /// <param name="Variant">The top bits of the 17th hex digit.</param>
    /// <param name="Timestamp">The embedded time for v1, v6 and v7; null for other versions.</param>
    /// <param name="RandomHex">v4: all 122 random bits; v7: the 74 bits of rand_a + rand_b; otherwise empty.</param>
    /// <param name="RandA">v7: the 12 bits after the version digit, as 3 hex digits.</param>
    /// <param name="RandB">v7: the 15 hex digits after the variant digit.</param>
    /// <param name="Special">The Nil or Max UUID, which have no version.</param>
    public sealed record Ok(Guid Value, int Version, UuidVariant Variant, UuidTimestamp? Timestamp,
                            string RandomHex, string? RandA, string? RandB, UuidSpecial Special) : UuidDecodeResult;

    /// <summary>Not a UUID.</summary>
    /// <param name="Problems">Everything that is wrong, in the order the sentence names them.</param>
    /// <param name="HexDigitCount">Characters other than hyphens: each one takes a hex digit's place.</param>
    public sealed record Invalid(IReadOnlyList<UuidProblem> Problems, int HexDigitCount) : UuidDecodeResult;
}

/// <summary>The time embedded in a v1, v6 or v7 UUID.</summary>
/// <param name="Utc">UTC (<see cref="DateTimeKind.Utc"/>), as everything stored in the app.</param>
/// <param name="UnixMs">v7 only: the 48-bit Unix milliseconds as written in the UUID.</param>
public sealed record UuidTimestamp(DateTime Utc, long? UnixMs);

/// <summary>One thing wrong with a value that should be a UUID.</summary>
/// <param name="Position">1-based character position within the trimmed input; null for "the whole value" problems.</param>
/// <param name="Character">The character at <paramref name="Position"/>.</param>
/// <param name="Message">A clause for the error sentence: "Character 15 “g” is not a hex digit".</param>
public sealed record UuidProblem(int? Position, char? Character, string Message);

/// <summary>RFC 9562 §4.1: the layout family, from the top bits of the 17th hex digit.</summary>
public enum UuidVariant
{
    /// <summary><c>0xxx</c>: Apollo NCS, before RFC 4122.</summary>
    Ncs,

    /// <summary><c>10xx</c>: RFC 9562 (and 4122). Every v1–v8 UUID.</summary>
    Rfc9562,

    /// <summary><c>110x</c>: old Microsoft COM GUIDs.</summary>
    Microsoft,

    /// <summary><c>111x</c>: reserved for the future.</summary>
    Reserved,
}

/// <summary>The two UUIDs RFC 9562 names: all zeros and all ones.</summary>
public enum UuidSpecial
{
    None,
    Nil,
    Max,
}

/// <summary>The result of validating a dropped list.</summary>
/// <param name="Valid">Entries that are UUIDs.</param>
/// <param name="Invalid">Entries that are not.</param>
/// <param name="FirstInvalid">The first <see cref="UuidDecoder.MaxListedInvalid"/> invalid entries with their 1-based line.</param>
public sealed record BulkValidation(int Valid, int Invalid, IReadOnlyList<(int Line, string Value, string Reason)> FirstInvalid);
