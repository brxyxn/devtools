using System.Diagnostics;
using DevTools.Core.Diff;

namespace DevTools.Core.Tests.Diff;

/// <summary>Copy as patch: the output applies cleanly with <c>git apply --check</c>, and applying it gives the right side.</summary>
public sealed class UnifiedPatchTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("devtools-patch-").FullName;

    private static DiffResult Diff(string left, string right, DiffOptions o) =>
        TextDiff.Compute(left, right, o, TestContext.Current.CancellationToken);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Diff", "Fixtures", name));

    public static TheoryData<string, string> FixturePairs => new()
    {
        { "OrderService.v1.cs.txt", "OrderService.v2.cs.txt" },
        { "NoNewline.v1.txt", "NoNewline.v2.txt" },
    };

    [Theory]
    [MemberData(nameof(FixturePairs))]
    public void Fixture_patches_apply_with_git(string before, string after)
    {
        var (left, right) = (Fixture(before), Fixture(after));

        AssertApplies(left, right, "file.txt");
    }

    [Fact]
    public void Sample_patch_applies_and_names_both_files()
    {
        var patch = UnifiedPatch.Format(Diff(DiffSamples.Left, DiffSamples.Right, DiffOptions.Exact), DiffSamples.LeftName, DiffSamples.RightName);

        Assert.StartsWith("--- a/appsettings.json\n+++ b/appsettings.Staging.json\n@@ -1,", patch);
        AssertApplies(DiffSamples.Left, DiffSamples.Right, "appsettings.json");
    }

    [Theory]
    [InlineData("", "a\nb\n")]
    [InlineData("a\nb\n", "")]
    [InlineData("a\r\nb\r\nc\r\n", "a\r\nB\r\nc\r\nd\r\n")]
    [InlineData("a\nb", "a\nb\n")]
    [InlineData("x\n", "y")]
    [InlineData("1\n2\n3\n4\n5\n6\n7\n8\n9\n10\n11\n12\n13\n14\n15\n", "1\n2x\n3\n4\n5\n6\n7\n8\n9\n10\n11\n12\n13\n14x\n15\n")]
    public void Edge_case_patches_apply(string left, string right) => AssertApplies(left, right, "edge.txt");

    [Fact]
    public void Uses_three_lines_of_context_and_separate_hunks_for_distant_changes()
    {
        var left = string.Concat(Enumerable.Range(1, 30).Select(i => $"line {i}\n"));
        var right = left.Replace("line 5\n", "line five\n").Replace("line 25\n", "line twenty-five\n");

        var patch = UnifiedPatch.Format(Diff(left, right, DiffOptions.Exact), "a.txt", "a.txt");

        Assert.Contains("@@ -2,7 +2,7 @@\n line 2\n line 3\n line 4\n-line 5\n+line five\n line 6\n", patch);
        Assert.Contains("@@ -22,7 +22,7 @@\n", patch);
        Assert.Equal(2, patch.Split("@@ -").Length - 1);
    }

    [Fact]
    public void Identical_sides_give_an_empty_patch() =>
        Assert.Equal("", UnifiedPatch.Format(Diff("same\n", "same\n", DiffOptions.Exact), "a", "b"));

    private void AssertApplies(string left, string right, string name)
    {
        var patch = UnifiedPatch.Format(Diff(left, right, DiffOptions.Exact), name, name);
        var file = Path.Combine(_dir, name);
        File.WriteAllText(file, left);
        File.WriteAllText(Path.Combine(_dir, "change.patch"), patch);

        Git("apply", "--check", "change.patch");
        Git("apply", "change.patch");

        Assert.Equal(right, File.Exists(file) ? File.ReadAllText(file) : "");
    }

    // DEV NOTE: Process.Start is Go's exec.Command; ArgumentList quotes each argument for us. core.autocrlf=false keeps
    // git from touching line endings, so the CRLF case is checked byte for byte.
    private void Git(params string[] args)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = _dir, RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in (string[])["-c", "core.autocrlf=false", .. args])
        {
            start.ArgumentList.Add(a);
        }

        using var git = Process.Start(start)!;
        var error = git.StandardError.ReadToEnd();
        git.WaitForExit();
        Assert.True(git.ExitCode == 0, $"git {string.Join(' ', args)} failed: {error}\n{File.ReadAllText(Path.Combine(_dir, "change.patch"))}");
    }
}
