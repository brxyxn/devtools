using System.Text;
using DevTools.Core.Uuid;
using DevTools.Tests.Shared;

namespace DevTools.Core.Tests.Uuid;

/// <summary>The v1.5.0 spec's Core cases: generator, formatter, decoder, list validation, wording and state.</summary>
public class UuidTests
{
    /// <summary>The mockup's v7: 2026-12-02 09:41:17.204 UTC.</summary>
    private const string MockupV7 = "01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03";

    private static readonly Guid _mockup = Guid.Parse(MockupV7);

    // 2026-12-02 09:41:17.204 UTC, the mockup's timestamp.
    private static FakeClock Frozen() => new(DateTimeOffset.FromUnixTimeMilliseconds(1796204477204));

    private static IReadOnlyList<Guid> Values(GenerateResult result) => Assert.IsType<GenerateResult.Ok>(result).Values;

    private static UuidDecodeResult.Ok Ok(string input) => Assert.IsType<UuidDecodeResult.Ok>(UuidDecoder.Decode(input));

    private static UuidDecodeResult.Invalid Invalid(string input) => Assert.IsType<UuidDecodeResult.Invalid>(UuidDecoder.Decode(input));

    // ---------- generate ----------

    [Fact]
    public void V4_batch_is_distinct_with_version_4_and_the_rfc_variant()
    {
        var values = Values(UuidGenerator.Generate(UuidVersion.V4, 25, TimeProvider.System));

        Assert.Equal(25, values.Count);
        Assert.Equal(25, values.Distinct().Count());
        Assert.All(values, v =>
        {
            var s = v.ToString("N");
            Assert.Equal('4', s[12]);
            Assert.Contains(s[16], "89ab"); // 10xx
        });
    }

    [Fact]
    public void V7_batch_with_a_frozen_clock_is_distinct_strictly_ascending_and_carries_the_frozen_ms()
    {
        var values = Values(UuidGenerator.Generate(UuidVersion.V7, UuidGenerator.MaxCount, Frozen()));

        Assert.Equal(UuidGenerator.MaxCount, values.Count);
        Assert.Equal(values.Count, values.Distinct().Count());
        var strings = values.Select(v => v.ToString("D")).ToList();
        for (var i = 1; i < strings.Count; i++)
        {
            Assert.True(string.CompareOrdinal(strings[i - 1], strings[i]) < 0, $"{strings[i - 1]} !< {strings[i]}");
        }

        Assert.All(values, v =>
        {
            var ok = Ok(v.ToString());
            Assert.Equal(7, ok.Version);
            Assert.Equal(UuidVariant.Rfc9562, ok.Variant);
            Assert.Equal(1796204477204, ok.Timestamp!.UnixMs);
        });
    }

    [Fact]
    public void V7_batch_spanning_milliseconds_is_still_ascending()
    {
        var clock = Frozen();
        var ticking = new TickingClock(clock);

        var values = Values(UuidGenerator.Generate(UuidVersion.V7, 500, ticking));

        var strings = values.Select(v => v.ToString("D")).ToList();
        Assert.Equal(strings.Order(StringComparer.Ordinal), strings);
        Assert.True(Ok(strings[^1]).Timestamp!.UnixMs > Ok(strings[0]).Timestamp!.UnixMs);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10_001)]
    [InlineData(-5)]
    public void Count_outside_1_to_10000_is_refused(int count)
    {
        var result = Assert.IsType<GenerateResult.CountOutOfRange>(UuidGenerator.Generate(UuidVersion.V7, count, Frozen()));
        Assert.Equal(count, result.Requested);
    }

    [Fact]
    public void Count_1_and_10000_are_accepted()
    {
        Assert.Single(Values(UuidGenerator.Generate(UuidVersion.V4, 1, TimeProvider.System)));
        Assert.Equal(10_000, Values(UuidGenerator.Generate(UuidVersion.V4, 10_000, TimeProvider.System)).Count);
    }

    // ---------- format ----------

    [Fact]
    public void Format_upper_without_hyphens_in_braces_and_as_guid_parse()
    {
        Assert.Equal("{01A236213B147C4E9A1F5D2E8B7C6A03}", UuidFormatter.Format(_mockup, new UuidFormat(Upper: true, Hyphens: false, UuidWrap.Braces)));
        Assert.Equal("Guid.Parse(\"01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03\")", UuidFormatter.Format(_mockup, new UuidFormat(Wrap: UuidWrap.GuidParse)));
        Assert.Equal("\"01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03\"", UuidFormatter.Format(_mockup, new UuidFormat(Wrap: UuidWrap.Quoted)));
        Assert.Equal(MockupV7, UuidFormatter.Format(_mockup, new UuidFormat()));
    }

    [Fact]
    public void Parts_split_at_the_timestamp_and_version_digit()
    {
        Assert.Equal(new UuidParts("", "01a23621-3b14", "-", '7', "c4e-9a1f-5d2e8b7c6a03", ""), UuidFormatter.Parts(_mockup, new UuidFormat()));
        Assert.Equal(new UuidParts("{", "01A236213B14", "", '7', "C4E9A1F5D2E8B7C6A03", "}"),
            UuidFormatter.Parts(_mockup, new UuidFormat(Upper: true, Hyphens: false, UuidWrap.Braces)));
    }

    [Fact]
    public void Join_with_each_separator()
    {
        var a = Guid.Parse("00000000-0000-4000-8000-000000000001");
        var b = Guid.Parse("00000000-0000-4000-8000-000000000002");
        var sa = a.ToString();
        var sb = b.ToString();
        var plain = new UuidFormat();

        Assert.Equal($"{sa}\n{sb}", UuidFormatter.Join([a, b], plain, CopySeparator.NewLine));
        Assert.Equal($"{sa},{sb}", UuidFormatter.Join([a, b], plain, CopySeparator.Comma));
        Assert.Equal($"\"{sa}\",\"{sb}\"", UuidFormatter.Join([a, b], plain, CopySeparator.CommaQuoted));
        Assert.Equal($"[\"{sa}\",\"{sb}\"]", UuidFormatter.Join([a, b], plain, CopySeparator.JsonArray));

        // Already quoted by the wrap: not quoted again.
        var quoted = new UuidFormat(Wrap: UuidWrap.Quoted);
        Assert.Equal($"\"{sa}\",\"{sb}\"", UuidFormatter.Join([a, b], quoted, CopySeparator.CommaQuoted));
        Assert.Equal($"[\"{sa}\",\"{sb}\"]", UuidFormatter.Join([a, b], quoted, CopySeparator.JsonArray));

        // Guid.Parse("…") inside a JSON array stays valid JSON.
        var json = UuidFormatter.Join([a], new UuidFormat(Wrap: UuidWrap.GuidParse), CopySeparator.JsonArray);
        Assert.Equal($"[\"Guid.Parse(\\\"{sa}\\\")\"]", json);
        Assert.Equal($"Guid.Parse(\"{sa}\")", System.Text.Json.JsonSerializer.Deserialize<string[]>(json)![0]);

        Assert.Equal("[]", UuidFormatter.Join([], plain, CopySeparator.JsonArray));
    }

    [Fact]
    public void File_name_names_version_and_count()
    {
        Assert.Equal("uuids-v7-25.txt", UuidFormatter.FileName(UuidVersion.V7, 25));
        Assert.Equal("uuids-v4-10000.txt", UuidFormatter.FileName(UuidVersion.V4, 10_000));
    }

    // ---------- decode ----------

    [Fact]
    public void Decode_the_mockup_v7()
    {
        var ok = Ok(MockupV7);

        Assert.Equal(_mockup, ok.Value);
        Assert.Equal(7, ok.Version);
        Assert.Equal(UuidVariant.Rfc9562, ok.Variant);
        Assert.Equal(1796204477204, ok.Timestamp!.UnixMs);
        Assert.Equal(new DateTime(2026, 12, 2, 9, 41, 17, 204, DateTimeKind.Utc), ok.Timestamp.Utc);
        Assert.Equal(DateTimeKind.Utc, ok.Timestamp.Utc.Kind);
        Assert.Equal("c4e", ok.RandA);
        Assert.Equal("a1f5d2e8b7c6a03", ok.RandB);
        Assert.Equal(UuidSpecial.None, ok.Special);
        Assert.Equal(19, ok.RandomHex.Length); // 74 bits
        Assert.Equal("2026-12-02 09:41:17.204 UTC", UuidText.Utc(ok.Timestamp.Utc));
        Assert.Equal("1796204477204 · 0x01a236213b14", UuidText.UnixMs(1796204477204));
        Assert.Equal("7 (bits 48–51 = 0111)", UuidText.VersionBits(7));
        Assert.Equal("RFC 9562 (10xx · 0x9)", UuidText.Variant(ok.Variant, '9'));
        Assert.Equal("Version 7 · Unix time + random", UuidText.VersionBadge(7));
    }

    [Theory]
    [InlineData("{01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03}")]
    [InlineData("\"01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03\"")]
    [InlineData("Guid.Parse(\"01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03\")")]
    [InlineData("urn:uuid:01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03")]
    [InlineData("URN:UUID:01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03")]
    [InlineData("01a236213b147c4e9a1f5d2e8b7c6a03")]
    [InlineData("01A23621-3B14-7C4E-9A1F-5D2E8B7C6A03")]
    [InlineData("  \t01a23621-3b14-7c4e-9a1f-5d2e8b7c6a03 \n")]
    [InlineData("\"{01A236213B147C4E9A1F5D2E8B7C6A03}\"")]
    public void Decode_accepts_every_common_form(string input)
    {
        var ok = Ok(input);
        Assert.Equal(_mockup, ok.Value);
        Assert.Equal(1796204477204, ok.Timestamp!.UnixMs);
    }

    [Fact]
    public void Decode_the_mockup_error_names_the_bad_character_and_the_digit_count()
    {
        var invalid = Invalid("01a23621-3b14-gc4e-9a1f-5d2e8b7c6a0");

        Assert.Equal(31, invalid.HexDigitCount);
        Assert.Equal(2, invalid.Problems.Count);
        Assert.Equal(15, invalid.Problems[0].Position);
        Assert.Equal('g', invalid.Problems[0].Character);
        Assert.Null(invalid.Problems[1].Position);
        Assert.Equal("Character 15 “g” is not a hex digit, and the value has 31 hex digits — a UUID needs 32 (8-4-4-4-12).",
            UuidText.ProblemSentence(invalid.Problems));
    }

    [Fact]
    public void Positions_count_within_the_trimmed_input_including_the_wrap()
    {
        var invalid = Invalid("   {01a23621-3b14-xc4e-9a1f-5d2e8b7c6a03}  ");

        Assert.Equal(16, Assert.Single(invalid.Problems).Position); // "{" is character 1
        Assert.Equal(32, invalid.HexDigitCount);
    }

    [Fact]
    public void Many_bad_characters_are_summed_up_and_misplaced_hyphens_named()
    {
        var many = Invalid("zzzzz");
        Assert.Equal("Character 1 “z” is not a hex digit, Character 2 “z” is not a hex digit, Character 3 “z” is not a hex digit, 2 more characters are not hex digits, and the value has 5 hex digits — a UUID needs 32 (8-4-4-4-12).",
            UuidText.ProblemSentence(many.Problems));

        var hyphen = Invalid("01a2362-13b14-7c4e-9a1f-5d2e8b7c6a03");
        Assert.Equal("Character 8 “-” is out of place — hyphens split a UUID 8-4-4-4-12.", UuidText.ProblemSentence(hyphen.Problems));

        var partial = Invalid("01a23621-3b147c4e9a1f5d2e8b7c6a03");
        Assert.Equal("Some hyphens are missing — use all four (8-4-4-4-12) or none.", UuidText.ProblemSentence(partial.Problems));

        Assert.Equal("The value is empty.", UuidText.ProblemSentence(Invalid("   ").Problems));
    }

    [Fact]
    public void Rfc_9562_test_vectors_for_v1_and_v6_give_the_same_time()
    {
        var expected = new DateTime(2022, 2, 22, 19, 22, 22, DateTimeKind.Utc);

        var v1 = Ok("c232ab00-9414-11ec-b3c8-9f6bdeced846");
        Assert.Equal(1, v1.Version);
        Assert.Equal(expected, v1.Timestamp!.Utc);
        Assert.Null(v1.Timestamp.UnixMs);
        Assert.Null(v1.RandA);

        var v6 = Ok("1ec9414c-232a-6b00-b3c8-9f6bdeced846");
        Assert.Equal(6, v6.Version);
        Assert.Equal(expected, v6.Timestamp!.Utc);
    }

    [Fact]
    public void V4_random_part_is_all_122_bits()
    {
        var ok = Ok("ffffffff-ffff-4fff-bfff-ffffffffffff");

        Assert.Equal(4, ok.Version);
        Assert.Null(ok.Timestamp);
        Assert.Equal("3" + new string('f', 30), ok.RandomHex); // 122 ones: 2 + 30 × 4 bits
        Assert.Equal("Version 4 · random", UuidText.VersionBadge(4));
    }

    [Fact]
    public void Nil_and_max_are_special_and_variants_are_named()
    {
        Assert.Equal(UuidSpecial.Nil, Ok("00000000-0000-0000-0000-000000000000").Special);
        Assert.Equal(UuidSpecial.Max, Ok("FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF").Special);

        Assert.Equal(UuidVariant.Ncs, Ok("01a23621-3b14-7c4e-7a1f-5d2e8b7c6a03").Variant);
        Assert.Equal(UuidVariant.Microsoft, Ok("01a23621-3b14-7c4e-ca1f-5d2e8b7c6a03").Variant);
        Assert.Equal(UuidVariant.Reserved, Ok("01a23621-3b14-7c4e-ea1f-5d2e8b7c6a03").Variant);
        Assert.Equal("Microsoft (110x)", UuidText.Variant(UuidVariant.Microsoft, 'c'));
        Assert.Equal("Version 3", UuidText.VersionBadge(3));
    }

    [Fact]
    public void Real_guids_round_trip_through_decode()
    {
        var v7 = Guid.CreateVersion7();
        Assert.Equal(v7, Ok(v7.ToString("B")).Value);
        Assert.Equal(7, Ok(v7.ToString()).Version);
        var v4 = Guid.NewGuid();
        Assert.Equal(4, Ok(v4.ToString("N")).Version);
    }

    // ---------- validate many ----------

    [Fact]
    public void Validate_three_lines_with_one_bad()
    {
        var text = $"""
            {MockupV7}
            not-a-uuid

            {Guid.NewGuid()}
            """.ReplaceLineEndings("\n");

        var result = UuidDecoder.ValidateMany(text, csv: false);

        Assert.Equal(2, result.Valid);
        Assert.Equal(1, result.Invalid);
        var (line, value, reason) = Assert.Single(result.FirstInvalid);
        Assert.Equal(2, line);
        Assert.Equal("not-a-uuid", value);
        Assert.StartsWith("Character 1 “n” is not a hex digit", reason);
        Assert.Equal("2 valid · 1 invalid", UuidText.BulkSummary(result));
    }

    [Fact]
    public void Validate_csv_cells_skips_a_header_and_handles_quotes_and_crlf()
    {
        var text = $"id,name\r\n\"{MockupV7}\",alice\r\n{{{MockupV7}}},\"bob, jr\"\r\n";

        var result = UuidDecoder.ValidateMany(text, csv: true);

        Assert.Equal(2, result.Valid);
        Assert.Equal(2, result.Invalid); // the names
        Assert.Equal([(2, "alice"), (3, "bob, jr")], result.FirstInvalid.Select(f => (f.Line, f.Value)));
    }

    [Fact]
    public void Validate_lists_at_most_20_invalid_entries()
    {
        var text = string.Join('\n', Enumerable.Range(1, 30).Select(i => $"bad{i}"));

        var result = UuidDecoder.ValidateMany(text, csv: false);

        Assert.Equal(30, result.Invalid);
        Assert.Equal(UuidDecoder.MaxListedInvalid, result.FirstInvalid.Count);
        Assert.Equal(20, result.FirstInvalid[^1].Line);
        Assert.Equal("0 valid · 30 invalid", UuidText.BulkSummary(result));
    }

    // ---------- wording and state ----------

    [Fact]
    public void Wording_for_list_head_status_and_toasts()
    {
        Assert.Equal("25 × v7", UuidText.ListHead(25, UuidVersion.V7));
        Assert.Equal("10,000 × v4", UuidText.ListHead(10_000, UuidVersion.V4));
        Assert.Equal("25 generated · v7 · sorted by time", UuidText.Generated(25, UuidVersion.V7));
        Assert.Equal("25 generated · v4", UuidText.Generated(25, UuidVersion.V4));
        Assert.Equal("Copied 25 UUIDs (one per line)", UuidText.CopiedAll(25, CopySeparator.NewLine));
        Assert.Equal("Copied 2 UUIDs (comma-separated)", UuidText.CopiedAll(2, CopySeparator.Comma));
        Assert.Equal("Copied 2 UUIDs (comma-separated, quoted)", UuidText.CopiedAll(2, CopySeparator.CommaQuoted));
        Assert.Equal("Copied 1 UUID (as JSON array)", UuidText.CopiedAll(1, CopySeparator.JsonArray));
    }

    [Fact]
    public void Options_round_trip_and_unknown_values_fall_back()
    {
        var format = new UuidFormat(Upper: true, Hyphens: false, UuidWrap.GuidParse);
        var saved = UuidOptions.From(UuidVersion.V4, 100, format, CopySeparator.JsonArray);

        Assert.Equal(new UuidOptions("v4", 100, true, false, "guid-parse", "json-array"), saved);
        Assert.Equal(UuidVersion.V4, saved.VersionValue);
        Assert.Equal(format, saved.FormatValue);
        Assert.Equal(CopySeparator.JsonArray, saved.SeparatorValue);

        var odd = new UuidOptions("v9", 0, Wrap: "??", Separator: "tabs");
        Assert.Equal(UuidVersion.V7, odd.VersionValue);
        Assert.Equal(UuidOptions.DefaultCount, odd.CountValue);
        Assert.Equal(UuidWrap.None, odd.FormatValue.Wrap);
        Assert.Equal(CopySeparator.NewLine, odd.SeparatorValue);

        var json = System.Text.Json.JsonSerializer.Serialize(saved);
        Assert.Equal("""{"version":"v4","count":100,"upper":true,"hyphens":false,"wrap":"guid-parse","separator":"json-array"}""", json);
    }

    // ---------- performance (skipped in CI) ----------

    [Fact]
    [Trait("Category", "Perf")]
    public void Ten_thousand_v7_generate_sort_and_format_within_50_ms()
    {
        var text = "";
        PerfBudget.Within(TimeSpan.FromMilliseconds(50), "10 000 v7 generate + format", () =>
        {
            var values = Values(UuidGenerator.Generate(UuidVersion.V7, UuidGenerator.MaxCount, TimeProvider.System));
            text = UuidFormatter.Join(values, new UuidFormat(Upper: true, Wrap: UuidWrap.Quoted), CopySeparator.JsonArray);
        });

        Assert.True(text.Length > 380_000);
    }

    [Fact]
    [Trait("Category", "Perf")]
    public void Five_megabytes_of_lines_validate_within_a_second()
    {
        var builder = new StringBuilder();
        while (builder.Length < UuidLimits.MaxDropBytes - 40)
        {
            builder.Append(Guid.NewGuid()).Append('\n');
        }

        var text = builder.ToString();
        PerfBudget.Within(TimeSpan.FromSeconds(1), "5 MB UUID list validate", () =>
        {
            var result = UuidDecoder.ValidateMany(text, csv: false);
            Assert.True(result.Valid > 130_000);
            Assert.Equal(0, result.Invalid);
        });
    }

    /// <summary>Moves 1 ms forward every 7 reads, so one batch spans several milliseconds.</summary>
    private sealed class TickingClock(FakeClock inner) : TimeProvider
    {
        private int _reads;

        public override DateTimeOffset GetUtcNow()
        {
            if (++_reads % 7 == 0)
            {
                inner.Advance(TimeSpan.FromMilliseconds(1));
            }

            return inner.GetUtcNow();
        }
    }
}
