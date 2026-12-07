// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Pins the viewer-timing phase plan, its argument checks, deadline and exit code, without a window.</summary>
public sealed class ViewerTimingPlanTests : IDisposable
{
    private static readonly string[] ExpectedPhases = ["adoption-cold", "adoption-warm", "orbit", "fly", "idle"];

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("nmt-viewer-timing-");

    /// <summary>Removes the files the cases created.</summary>
    public void Dispose() => _directory.Delete(true);

    /// <summary>Every file runs the same five phases in one order; adoptions run until they present.</summary>
    [Fact]
    public void PhasesRunInTheirFixedOrderAndOnlyTheLastThreeAreTimed()
    {
        Assert.Equal<string>(ExpectedPhases, ViewerTimingPlan.Phases);
        Assert.False(ViewerTimingPlan.IsTimed(ViewerTimingPlan.AdoptionCold));
        Assert.False(ViewerTimingPlan.IsTimed(ViewerTimingPlan.AdoptionWarm));
        Assert.True(ViewerTimingPlan.IsTimed(ViewerTimingPlan.Orbit));
        Assert.True(ViewerTimingPlan.IsTimed(ViewerTimingPlan.Fly));
        Assert.True(ViewerTimingPlan.IsTimed(ViewerTimingPlan.Idle));
    }

    /// <summary>
    ///     The deadline is 60 s of startup, then for each file two 90 s adoptions and three timed phases of a 0.25 s
    ///     settle, the span and a 10 s tick allowance; the skipped fly phase is counted as if it ran.
    /// </summary>
    /// <param name="files">How many files the run measures.</param>
    /// <param name="seconds">The span of each timed phase.</param>
    /// <param name="expectedSeconds">The independent sum.</param>
    [Theory]
    [InlineData(1, 1, 273.75)]
    [InlineData(1, 10, 300.75)]
    [InlineData(2, 10, 541.5)]
    [InlineData(3, 600, 6092.25)]
    public void DeadlineCoversStartupBothAdoptionsAndEveryTimedPhase(int files, double seconds, double expectedSeconds)
    {
        var paths = Enumerable.Range(0, files).Select(index => CreateFile($"model{index}.psx")).ToArray();
        var plan = ViewerTimingPlan.Create(paths, Output(), seconds, 1280, 720);

        Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), plan.Deadline);
        Assert.Equal(files * 5, plan.ExpectedRows);
        Assert.True(ViewerTimingPlan.WatchdogGrace > TimeSpan.Zero);
    }

    /// <summary>
    ///     A timed phase that waits for composition ticks may run its span and 10 s more before it fails on its own,
    ///     and the deadline leaves room for every phase to reach its own limit first.
    /// </summary>
    /// <param name="seconds">The span of each timed phase.</param>
    /// <param name="limitSeconds">The longest one timed phase may wait.</param>
    [Theory]
    [InlineData(1d, 11d)]
    [InlineData(2.5, 12.5)]
    [InlineData(600d, 610d)]
    public void ATimedPhaseMayRunItsSpanAndOneTickAllowance(double seconds, double limitSeconds)
    {
        var plan = ViewerTimingPlan.Create([CreateFile("a.psx"), CreateFile("b.psx")], Output(), seconds, 1280, 720);

        Assert.Equal(TimeSpan.FromSeconds(10), ViewerTimingPlan.TickAllowance);
        Assert.Equal(TimeSpan.FromSeconds(limitSeconds), plan.TimedPhaseLimit);
        var phaseLimits = ViewerTimingPlan.AdoptionAllowance * 2 +
                          (ViewerTimingPlan.Settle + plan.TimedPhaseLimit) * 3;
        Assert.Equal(ViewerTimingPlan.StartupAllowance + phaseLimits * 2, plan.Deadline);
    }

    /// <summary>A row reports the timed span for a timed phase and zero for an adoption.</summary>
    [Fact]
    public void RowSecondsFollowThePhaseKind()
    {
        var plan = ViewerTimingPlan.Create([CreateFile("model.psx")], Output(), 2.5, 1280, 720);

        Assert.Equal(0d, plan.SecondsFor(ViewerTimingPlan.AdoptionCold));
        Assert.Equal(0d, plan.SecondsFor(ViewerTimingPlan.AdoptionWarm));
        Assert.Equal(2.5, plan.SecondsFor(ViewerTimingPlan.Orbit));
        Assert.Equal(2.5, plan.SecondsFor(ViewerTimingPlan.Fly));
        Assert.Equal(2.5, plan.SecondsFor(ViewerTimingPlan.Idle));
    }

    /// <summary>Paths become full paths and the files keep the order they were given in.</summary>
    [Fact]
    public void ResolvesFullPathsAndKeepsTheGivenOrder()
    {
        var first = CreateFile("z.psx");
        var second = CreateFile("a.psx");
        string[] expected = [Path.GetFullPath(first), Path.GetFullPath(second)];
        var plan = ViewerTimingPlan.Create([first, second], Output(), 2.5, 640, 480);

        Assert.Equal<string>(expected, plan.Files);
        Assert.Equal(Path.GetFullPath(Output()), plan.JsonPath);
        Assert.Equal(2.5, plan.Seconds);
        Assert.Equal(640, plan.Width);
        Assert.Equal(480, plan.Height);
    }

    /// <summary>The timed span must be a finite number from 1 to 600 seconds.</summary>
    /// <param name="seconds">A span outside the range.</param>
    [Theory]
    [InlineData(0d)]
    [InlineData(0.5)]
    [InlineData(-10d)]
    [InlineData(600.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void RejectsTimedSpansOutsideOneToSixHundredSeconds(double seconds)
    {
        var file = CreateFile("model.psx");

        Assert.ThrowsAny<ArgumentException>(() => ViewerTimingPlan.Create([file], Output(), seconds, 1280, 720));
    }

    /// <summary>The range's own ends are accepted.</summary>
    /// <param name="seconds">The shortest or longest span.</param>
    /// <param name="width">The smallest or largest width.</param>
    /// <param name="height">The smallest or largest height.</param>
    [Theory]
    [InlineData(1d, 64, 64)]
    [InlineData(600d, 7680, 7680)]
    public void AcceptsTheEndsOfEveryRange(double seconds, int width, int height)
    {
        var plan = ViewerTimingPlan.Create([CreateFile("model.psx")], Output(), seconds, width, height);

        Assert.Equal(seconds, plan.Seconds);
        Assert.Equal(width, plan.Width);
        Assert.Equal(height, plan.Height);
    }

    /// <summary>The window's client size must be between 64 and 7680 pixels each way.</summary>
    /// <param name="width">The requested width.</param>
    /// <param name="height">The requested height.</param>
    [Theory]
    [InlineData(63, 720)]
    [InlineData(1280, 63)]
    [InlineData(7681, 720)]
    [InlineData(1280, 7681)]
    [InlineData(-1280, 720)]
    public void RejectsWindowSizesOutsideTheRange(int width, int height)
    {
        var file = CreateFile("model.psx");

        Assert.ThrowsAny<ArgumentException>(() => ViewerTimingPlan.Create([file], Output(), 10, width, height));
    }

    /// <summary>Every file must exist, and the output may be neither a folder nor one of the files.</summary>
    [Fact]
    public void RejectsMissingFilesAndOutputsThatAreFoldersOrInputs()
    {
        var file = CreateFile("model.psx");
        var missing = Path.Combine(_directory.FullName, "missing.psx");

        Assert.ThrowsAny<ArgumentException>(() => ViewerTimingPlan.Create([missing], Output(), 10, 1280, 720));
        Assert.ThrowsAny<ArgumentException>(() => ViewerTimingPlan.Create([file, missing], Output(), 10, 1280, 720));
        Assert.ThrowsAny<ArgumentException>(() => ViewerTimingPlan.Create([file, " "], Output(), 10, 1280, 720));
        Assert.ThrowsAny<ArgumentException>(() => ViewerTimingPlan.Create([], Output(), 10, 1280, 720));
        Assert.ThrowsAny<ArgumentException>(() =>
            ViewerTimingPlan.Create([file], _directory.FullName, 10, 1280, 720));
        Assert.ThrowsAny<ArgumentException>(() => ViewerTimingPlan.Create([file], file, 10, 1280, 720));
        Assert.ThrowsAny<ArgumentException>(() =>
            ViewerTimingPlan.Create([file], file.ToUpperInvariant(), 10, 1280, 720));
        Assert.ThrowsAny<ArgumentException>(() => ViewerTimingPlan.Create([file], " ", 10, 1280, 720));
    }

    /// <summary>A rejected request names the offending value in its message and creates nothing.</summary>
    [Fact]
    public void RejectionNamesTheMissingFileAndWritesNothing()
    {
        var missing = Path.Combine(_directory.FullName, "missing.psx");

        var error = Assert.ThrowsAny<ArgumentException>(() =>
            ViewerTimingPlan.Create([missing], Output(), 10, 1280, 720));

        Assert.Contains(missing, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Console.", error.Message, StringComparison.Ordinal);
        Assert.Empty(_directory.EnumerateFileSystemInfos());
    }

    /// <summary>The exit code is zero only when every phase of every file wrote its row and nothing failed.</summary>
    [Fact]
    public void ExitCodeIsZeroOnlyWhenEveryPhaseOfEveryFileWroteItsRow()
    {
        var plan = ViewerTimingPlan.Create([CreateFile("a.psx"), CreateFile("b.psx")], Output(), 10, 1280, 720);

        Assert.Equal(10, plan.ExpectedRows);
        Assert.Equal(0, plan.ExitCode(10, false));
        Assert.Equal(1, plan.ExitCode(9, false));
        Assert.Equal(1, plan.ExitCode(5, false));
        Assert.Equal(1, plan.ExitCode(0, false));
        Assert.Equal(1, plan.ExitCode(10, true));
    }

    private string CreateFile(string name)
    {
        var path = Path.Combine(_directory.FullName, name);
        File.WriteAllBytes(path, [0]);
        return path;
    }

    private string Output() => Path.Combine(_directory.FullName, "timing.jsonl");
}
