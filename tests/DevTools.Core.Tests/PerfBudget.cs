using System.Diagnostics;

namespace DevTools.Core.Tests;

/// <summary>
/// The one way every wall-clock (<c>Category=Perf</c>) test measures: one measurement at a time, warm up, then up to
/// five timed runs that stop at the first one inside the budget, with a looser budget in Debug builds.
/// </summary>
/// <remarks>
/// DEV NOTE: a time limit in a unit test checks the machine as much as the code. Go solves this with a separate tool:
/// <c>go test -bench</c> warms up, repeats the body <c>b.N</c> times until the timing is stable and reports ns/op, and
/// nothing fails on a number (you compare runs with <c>benchstat</c>). In TypeScript the same job goes to
/// <c>vitest bench</c> / tinybench (warm-up iterations, then many samples). The .NET equivalent is BenchmarkDotNet,
/// which is far too slow to run on every <c>dotnet test</c>. These tests sit in between: they still fail, because a
/// 10 MB input that takes three times longer is a bug users notice, but they only fail when the code is slow, not when
/// the machine is busy.
/// <list type="bullet">
/// <item><b>One at a time.</b> A lock keeps two Perf tests from timing each other; ordinary tests still run around
/// them. Run in parallel, the 10 MB tests took two to four times as long as one by one.</item>
/// <item><b>Warm-up run, not timed.</b> .NET compiles a method quickly first (tier 0) and recompiles hot ones with full
/// optimisation later (tier 1), much like V8's Ignition → TurboFan. Go has no such step: it compiles ahead of time.</item>
/// <item><b>Best of up to five runs</b>, stopping at the first one inside the budget, like <c>b.N</c> repetition but
/// keeping the minimum. Noise (another test project, the GC, the antivirus) only ever adds time, so the fastest run is
/// the closest to what the code costs; a real slowdown makes every run slow, so it still fails.</item>
/// <item><b>Debug budget ×3.</b> The budgets are written for Release (<c>-c Release</c>, what users run; Go has no
/// unoptimised mode, so <c>go test</c> always measures optimised code). A Debug build turns JIT optimisation off, and the
/// same code measured 2× (normalize) to 6× (minify) slower, so the plain <c>dotnet test</c> loop gets three times the
/// time. For the numbers that matter, run <c>dotnet test -c Release --filter-trait "Category=Perf"</c>.</item>
/// </list>
/// CI still skips these (<c>--filter-not-trait "Category=Perf"</c>): its runners are shared, so any wall-clock check
/// there would be measuring the other jobs.
/// </remarks>
internal static class PerfBudget
{
    private const int MaxRuns = 5;

    private static readonly Lock _oneAtATime = new(); // C# 13's Lock type: a mutex for `lock`, like Go's sync.Mutex

#if DEBUG
    private const double BuildFactor = 3;
#else
    private const double BuildFactor = 1;
#endif

    /// <summary>Times <paramref name="run"/> with a stopwatch and asserts the best run is inside the budget.</summary>
    public static TimeSpan Within(TimeSpan releaseBudget, string what, Action run) =>
        Within(releaseBudget, what, () =>
        {
            var watch = Stopwatch.StartNew();
            run();
            return watch.Elapsed;
        });

    /// <summary>
    /// Asserts the best of <paramref name="run"/>'s own timings is inside the budget. Use this overload when the code
    /// under test reports its own <c>Elapsed</c>, so setup (building the input) is not counted.
    /// </summary>
    public static TimeSpan Within(TimeSpan releaseBudget, string what, Func<TimeSpan> run)
    {
        var budget = releaseBudget * BuildFactor;
        var times = new List<TimeSpan>(MaxRuns);

        // xUnit runs test classes in parallel, so without this the 10 MB tests time each other (Go's `go test` runs a
        // package's tests one after another unless they call t.Parallel(), and never runs benchmarks in parallel).
        lock (_oneAtATime)
        {
            run(); // warm-up: JIT, tiering and first-touch allocations

            while (times.Count < MaxRuns)
            {
                // Start each run with a clean heap, so one run does not pay for the garbage of the one before
                // (BenchmarkDotNet does the same; Go's testing.B leaves it to the runtime).
                GC.Collect();
                GC.WaitForPendingFinalizers();
                times.Add(run());
                if (times[^1] < budget)
                {
                    break;
                }
            }
        }

        var best = times.Min();
        var all = string.Join(", ", times.Select(t => $"{t.TotalMilliseconds:0.#}"));
        TestContext.Current.TestOutputHelper?.WriteLine($"{what}: best {best.TotalMilliseconds:0.#} ms of [{all}], budget {budget.TotalMilliseconds:0} ms");
        Assert.True(best < budget, $"{what} took {best.TotalMilliseconds:0.#} ms at best (runs: {all} ms); budget {budget.TotalMilliseconds:0} ms");
        return best;
    }
}
