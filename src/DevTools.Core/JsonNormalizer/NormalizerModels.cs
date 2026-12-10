using DevTools.Core.Json;

namespace DevTools.Core.JsonNormalizer;

/// <summary>The case property names are converted to.</summary>
public enum KeyCase
{
    Pascal,
    Camel,
    Snake,
}

/// <summary>How an all-caps run such as <c>ID</c> or <c>HTTPS</c> is cased.</summary>
public enum AcronymStyle
{
    /// <summary>One word like any other: <c>userID</c> → <c>userId</c> / <c>user_id</c>.</summary>
    AsWords,

    /// <summary>Keeps its capitals, except as the first word of camelCase: <c>userID</c> → <c>userID</c> / <c>user_ID</c>.</summary>
    Preserve,
}

/// <summary>What happens when different keys of one object map to the same new key.</summary>
public enum CollisionRule
{
    /// <summary>The first key gets the name; the others get a suffix (<c>user_id</c>, <c>user_id_2</c>).</summary>
    KeepFirst,

    /// <summary>The second key gets the name; the first gets a suffix (<c>user_id_2</c>, <c>user_id</c>).</summary>
    KeepSecond,

    /// <summary>The colliding keys keep their input names (the output is mixed case).</summary>
    LeaveUnrenamed,

    /// <summary>No output while collisions exist.</summary>
    Fail,
}

/// <summary>What <see cref="JsonKeyNormalizer.Normalize"/> does.</summary>
/// <param name="Case">Target case (snake_case by default).</param>
/// <param name="Recursive">Off: only the keys of the root object, or of each object directly inside a root array.</param>
/// <param name="Acronyms">How all-caps runs are cased.</param>
/// <param name="SortKeys">Sort members by their new key (ordinal, stable) and pretty-print with the input's indent.</param>
/// <param name="Collisions">How key collisions are resolved.</param>
public sealed record NormalizeOptions(
    KeyCase Case = KeyCase.Snake,
    bool Recursive = true,
    AcronymStyle Acronyms = AcronymStyle.AsWords,
    bool SortKeys = false,
    CollisionRule Collisions = CollisionRule.KeepFirst);

/// <summary>One key written under a new name.</summary>
/// <param name="Path">JSONPath of the object the key is in, with input names: <c>$.Users[0].profile</c>.</param>
/// <param name="Before">The input key (decoded).</param>
/// <param name="After">The output key.</param>
/// <param name="InputAt">Where the key's opening quote is in the input.</param>
/// <param name="OutputAt">Where the key's opening quote is in the output (default when there is no output).</param>
/// <param name="IsCollision">The key got a collision suffix (<c>user_id_2</c>).</param>
public sealed record KeyRename(string Path, string Before, string After, TextPosition InputAt, TextPosition OutputAt, bool IsCollision);

/// <summary>Different keys of one object that map to the same new key.</summary>
/// <param name="ObjectPath">JSONPath of the object, with input names.</param>
/// <param name="InputKeys">The colliding input keys, in input order: <c>["user_id", "userId"]</c>.</param>
/// <param name="Target">The key they all map to: <c>user_id</c>.</param>
/// <param name="OutputKeys">What each input key became, same order: <c>["user_id", "user_id_2"]</c>.</param>
/// <param name="OutputAt">The output line to show: the first key not written as <see cref="Target"/> (default without output).</param>
public sealed record KeyCollision(string ObjectPath, IReadOnlyList<string> InputKeys, string Target,
                                  IReadOnlyList<string> OutputKeys, TextPosition OutputAt);

/// <summary>
/// The outcome of a normalize run. Valid input: <see cref="Output"/> is set (null under <see cref="CollisionRule.Fail"/>
/// while collisions exist). Invalid input: <see cref="Error"/> is set and nothing else. Empty input: neither.
/// </summary>
/// <param name="Output">The output text.</param>
/// <param name="Renames">Every key written under a new name, in input order.</param>
/// <param name="AlreadyInCase">Keys already in the target case (left as they are).</param>
/// <param name="Collisions">Key collisions, in input order.</param>
/// <param name="Error">The first syntax error.</param>
/// <param name="Elapsed">Parse + rename time.</param>
public sealed record NormalizeResult(string? Output, IReadOnlyList<KeyRename> Renames, int AlreadyInCase,
    IReadOnlyList<KeyCollision> Collisions, JsonSyntaxError? Error, TimeSpan Elapsed)
{
    public static readonly NormalizeResult Empty = new(null, [], 0, [], null, TimeSpan.Zero);

    /// <summary>The input's keys mix styles (some are not snake_case, some not camelCase, some not PascalCase).</summary>
    public bool MixedCase { get; init; }

    public bool IsEmpty => Output is null && Error is null && Collisions.Count == 0;

    /// <summary>Stopped by <see cref="CollisionRule.Fail"/>: valid input, collisions, no output.</summary>
    public bool IsStopped => Output is null && Error is null && Collisions.Count > 0;
}
