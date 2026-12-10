namespace DevTools.Core.Uuid;

/// <summary>Makes batches of v4 or v7 UUIDs.</summary>
public static class UuidGenerator
{
    public const int MinCount = 1;
    public const int MaxCount = 10_000;

    /// <summary>
    /// <paramref name="count"/> new UUIDs of <paramref name="version"/>. A v7 batch is sorted ascending by its "D"
    /// string, so it reads in creation order even inside one millisecond.
    /// </summary>
    // DEV NOTE: TimeProvider (.NET 8) is the injectable clock — like passing a clock interface in Go tests. The page
    // passes TimeProvider.System; tests pass a frozen fake, so "every timestamp equals the frozen ms" is checkable.
    public static GenerateResult Generate(UuidVersion version, int count, TimeProvider time)
    {
        if (count is < MinCount or > MaxCount)
        {
            return new GenerateResult.CountOutOfRange(count);
        }

        var values = new Guid[count];
        if (version == UuidVersion.V7)
        {
            for (var i = 0; i < count; i++)
            {
                values[i] = Guid.CreateVersion7(time.GetUtcNow());
            }

            // Guid.CreateVersion7 fills the 12 rand_a bits at random (no counter inside a millisecond, RFC 9562
            // method 1), so two UUIDs from the same ms come out in random order. Sorting the batch by its string form
            // (RFC byte order) fixes that within the batch. Sorting keys + values together is one Array.Sort call:
            // like sort.Slice over a slice of {key, value} pairs in Go.
            var keys = new string[count];
            for (var i = 0; i < count; i++)
            {
                keys[i] = values[i].ToString("D");
            }

            Array.Sort(keys, values, StringComparer.Ordinal);
        }
        else
        {
            for (var i = 0; i < count; i++)
            {
                values[i] = Guid.NewGuid();
            }
        }

        return new GenerateResult.Ok(values);
    }
}
