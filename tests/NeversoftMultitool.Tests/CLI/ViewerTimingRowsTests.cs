// SPDX-License-Identifier: 0BSD
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Pins the viewer-timing JSON rows: field set and order, rounding, and the two acceptance verdicts.</summary>
public sealed class ViewerTimingRowsTests
{
    private const string ModelPath = @"C:\models\goldfish.psx";

    private static readonly string[] AdoptionFields =
    [
        "file", "phase", "seconds", "requestIdentity", "ordinal", "processCold", "admissionMs", "retirementMs",
        "preparationMs", "framingMs", "loadMs", "deviceResourcesMs", "firstFrameMs", "totalMs", "shaderCompilations",
        "shaderCacheHits", "pipelinesCreated", "pipelinesReused", "nmtPreparationMs"
    ];

    private static readonly string[] FrameFields =
    [
        "file", "phase", "seconds", "playing", "frames", "compositionTicks", "elapsedSeconds", "fpsAverage",
        "frameAvgMs", "frameMaxMs", "stallCount", "callbackAvgMs", "callbackMaxMs", "renderAvgMs",
        "updateAndRecordAvgMs", "presentAvgMs", "fenceWaitAvgMs", "inputEntry", "inputsRecorded",
        "inputLatencyCount", "inputLatencyAvgMs", "inputLatencyMaxMs", "lastDrawCount", "viewportWidth",
        "viewportHeight", "meetsFrameRate", "stallFree"
    ];

    private static readonly string[] NullWhenUnmeasured =
    [
        "frameAvgMs", "frameMaxMs", "callbackAvgMs", "callbackMaxMs", "renderAvgMs", "updateAndRecordAvgMs",
        "presentAvgMs", "fenceWaitAvgMs", "inputEntry", "inputLatencyAvgMs", "inputLatencyMaxMs", "lastDrawCount",
        "meetsFrameRate"
    ];

    private static readonly string[] SkippedFields = ["file", "phase", "seconds", "skipped", "reason"];

    private static readonly string[] FailureFields = ["file", "phase", "seconds", "failed", "failure"];

    /// <summary>An adoption row starts with the shared fields and carries every adoption phase, rounded to 0.001 ms.</summary>
    [Fact]
    public void AdoptionRowHasItsFieldsInOrderAndRoundsToThreeDecimals()
    {
        var row = ViewerTimingRows.Adoption(ModelPath, ViewerTimingPlan.AdoptionCold, new ViewerTimingAdoption(
            7, 1, true, 0.25, 0, 1.5, 2.25, 3.125, 40.0627, 16.6666, 63.7921, 4, 2, 3, 1, 12.3456));

        Assert.StartsWith("{\"file\":\"C:\\\\models\\\\goldfish.psx\",\"phase\":\"adoption-cold\",\"seconds\":0,",
            row, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        Assert.Equal<string>(AdoptionFields, Names(root));
        Assert.Equal(ModelPath, root.GetProperty("file").GetString());
        Assert.Equal(7, root.GetProperty("requestIdentity").GetInt64());
        Assert.Equal(1, root.GetProperty("ordinal").GetInt64());
        Assert.True(root.GetProperty("processCold").GetBoolean());
        Assert.Equal(0.25, root.GetProperty("admissionMs").GetDouble(), 6);
        Assert.Equal(0d, root.GetProperty("retirementMs").GetDouble(), 6);
        Assert.Equal(40.063, root.GetProperty("deviceResourcesMs").GetDouble(), 6);
        Assert.Equal(16.667, root.GetProperty("firstFrameMs").GetDouble(), 6);
        Assert.Equal(63.792, root.GetProperty("totalMs").GetDouble(), 6);
        Assert.Equal(4, root.GetProperty("shaderCompilations").GetInt64());
        Assert.Equal(2, root.GetProperty("shaderCacheHits").GetInt64());
        Assert.Equal(3, root.GetProperty("pipelinesCreated").GetInt64());
        Assert.Equal(1, root.GetProperty("pipelinesReused").GetInt64());
        Assert.Equal(12.346, root.GetProperty("nmtPreparationMs").GetDouble(), 6);
    }

    /// <summary>A later file's first adoption keeps the adoption-cold phase name but is not cold for the process.</summary>
    [Fact]
    public void AdoptionRowSaysWhenItIsNotColdForTheProcess()
    {
        var row = ViewerTimingRows.Adoption(ModelPath, ViewerTimingPlan.AdoptionCold, new ViewerTimingAdoption(
            9, 3, false, 0.25, 4, 1.5, 2.25, 3.125, 6, 16, 33.125, 0, 9, 0, 80, 12));

        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        Assert.Equal("adoption-cold", root.GetProperty("phase").GetString());
        Assert.Equal(3, root.GetProperty("ordinal").GetInt64());
        Assert.False(root.GetProperty("processCold").GetBoolean());
    }

    /// <summary>A timed row starts with the shared fields and carries the frame statistics and both verdicts.</summary>
    [Fact]
    public void FrameRowHasItsFieldsInOrder()
    {
        var row = ViewerTimingRows.Frames(ModelPath, ViewerTimingPlan.Orbit, 10, Frames(60.25), true);

        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        Assert.Equal<string>(FrameFields, Names(root));
        Assert.Equal("orbit", root.GetProperty("phase").GetString());
        Assert.Equal(10d, root.GetProperty("seconds").GetDouble(), 6);
        Assert.False(root.GetProperty("playing").GetBoolean());
        Assert.Equal(600, root.GetProperty("frames").GetInt64());
        Assert.Equal(601, root.GetProperty("compositionTicks").GetInt64());
        Assert.Equal(10d, root.GetProperty("elapsedSeconds").GetDouble(), 6);
        Assert.Equal(60.25, root.GetProperty("fpsAverage").GetDouble(), 6);
        Assert.Equal(16.667, root.GetProperty("frameAvgMs").GetDouble(), 6);
        Assert.Equal(21.5, root.GetProperty("frameMaxMs").GetDouble(), 6);
        Assert.Equal(0, root.GetProperty("stallCount").GetInt64());
        Assert.Equal("NativeSceneView.SetAppearance", root.GetProperty("inputEntry").GetString());
        Assert.Equal(ViewerTimingPlan.OrbitInputEntry, root.GetProperty("inputEntry").GetString());
        Assert.Equal(602, root.GetProperty("inputsRecorded").GetInt64());
        Assert.Equal(598, root.GetProperty("inputLatencyCount").GetInt64());
        Assert.Equal(17.1, root.GetProperty("inputLatencyAvgMs").GetDouble(), 6);
        Assert.Equal(33.4, root.GetProperty("inputLatencyMaxMs").GetDouble(), 6);
        Assert.Equal(12, root.GetProperty("lastDrawCount").GetInt32());
        Assert.Equal(1264, root.GetProperty("viewportWidth").GetInt32());
        Assert.Equal(648, root.GetProperty("viewportHeight").GetInt32());
        Assert.True(root.GetProperty("meetsFrameRate").GetBoolean());
        Assert.True(root.GetProperty("stallFree").GetBoolean());
    }

    /// <summary>
    ///     The frame-rate verdict holds the printed average to the 60 FPS floor as the rule is written, with no
    ///     allowance for a display whose composition clock runs at or under 60.
    /// </summary>
    /// <param name="framesPerSecond">The measured average.</param>
    /// <param name="printed">The average as the row prints it.</param>
    /// <param name="meets">Whether the row meets the floor.</param>
    [Theory]
    [InlineData(144.2, 144.2, true)]
    [InlineData(60d, 60d, true)]
    [InlineData(59.9996, 60d, true)]
    [InlineData(59.9994, 59.999, false)]
    [InlineData(59.94, 59.94, false)]
    [InlineData(0d, 0d, false)]
    public void FrameRateVerdictUsesThePrintedAverage(double framesPerSecond, double printed, bool meets)
    {
        var row = ViewerTimingRows.Frames(ModelPath, ViewerTimingPlan.Orbit, 10, Frames(framesPerSecond), true);

        using var document = JsonDocument.Parse(row);
        Assert.Equal(printed, document.RootElement.GetProperty("fpsAverage").GetDouble(), 6);
        Assert.Equal(meets, document.RootElement.GetProperty("meetsFrameRate").GetBoolean());
    }

    /// <summary>A phase that asks for no frames is not held to the frame-rate floor.</summary>
    [Fact]
    public void FrameRateVerdictIsNullWhenThePhaseIsNotJudged()
    {
        var row = ViewerTimingRows.Frames(ModelPath, ViewerTimingPlan.Idle, 10, Frames(0), false);

        using var document = JsonDocument.Parse(row);
        Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("meetsFrameRate").ValueKind);
        Assert.True(document.RootElement.GetProperty("stallFree").GetBoolean());
    }

    /// <summary>An idle row of a playing document says so and can be held to the floor like an orbit.</summary>
    [Fact]
    public void APlayingIdleRowSaysItPlaysAndCarriesAVerdict()
    {
        var playing = Frames(59.5) with { Playing = true, InputEntry = null, InputsRecorded = 0, InputLatencyCount = 0 };

        var row = ViewerTimingRows.Frames(ModelPath, ViewerTimingPlan.Idle, 10, playing, playing.Playing);

        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        Assert.Equal<string>(FrameFields, Names(root));
        Assert.True(root.GetProperty("playing").GetBoolean());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("inputEntry").ValueKind);
        Assert.Equal(0, root.GetProperty("inputsRecorded").GetInt64());
        Assert.False(root.GetProperty("meetsFrameRate").GetBoolean());
    }

    /// <summary>Any interval at or over the stall threshold makes the row not stall-free.</summary>
    [Fact]
    public void AStallMakesTheRowNotStallFree()
    {
        var row = ViewerTimingRows.Frames(ModelPath, ViewerTimingPlan.Orbit, 10, Frames(75, 2), true);

        using var document = JsonDocument.Parse(row);
        Assert.Equal(2, document.RootElement.GetProperty("stallCount").GetInt64());
        Assert.False(document.RootElement.GetProperty("stallFree").GetBoolean());
        Assert.True(document.RootElement.GetProperty("meetsFrameRate").GetBoolean());
    }

    /// <summary>An interval that is still open at the read counts as a stall once it reaches the threshold.</summary>
    /// <param name="openMilliseconds">The time since the newest present when the phase was read.</param>
    /// <param name="stalls">The stalls the phase then reports.</param>
    /// <param name="longest">The longest interval the phase then reports.</param>
    [Theory]
    [InlineData(0d, 0, 21.5)]
    [InlineData(16.7, 0, 21.5)]
    [InlineData(399.999, 0, 21.5)]
    [InlineData(400d, 1, 400d)]
    [InlineData(2500d, 1, 2500d)]
    public void AnIntervalStillOpenAtTheReadCountsAsAStall(double openMilliseconds, int stalls, double longest)
    {
        var closed = Frames(60).WithOpenInterval(openMilliseconds, 400);

        Assert.Equal(stalls, closed.StallCount);
        Assert.Equal(longest, closed.FrameMaximumMilliseconds, 6);
        Assert.Equal(600, closed.Frames);
    }

    /// <summary>A phase that presented nothing while frames were asked for is one stall as long as the phase.</summary>
    [Fact]
    public void APhaseWithoutFramesIsAStallWhenFramesWereAskedFor()
    {
        var closed = Empty().WithOpenInterval(10000.4, 400);

        var row = ViewerTimingRows.Frames(ModelPath, ViewerTimingPlan.Orbit, 10, closed, true);

        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        Assert.Equal(0, root.GetProperty("frames").GetInt64());
        Assert.Equal(1, root.GetProperty("stallCount").GetInt64());
        Assert.Equal(10000.4, root.GetProperty("frameMaxMs").GetDouble(), 6);
        Assert.False(root.GetProperty("stallFree").GetBoolean());
        Assert.False(root.GetProperty("meetsFrameRate").GetBoolean());
    }

    /// <summary>A stall the statistics already counted keeps its length when a shorter open interval is added.</summary>
    [Fact]
    public void AnOpenStallKeepsALongerRecordedInterval()
    {
        var recorded = Frames(30, 1) with { FrameMaximumMilliseconds = 900 };

        var closed = recorded.WithOpenInterval(450, 400);

        Assert.Equal(2, closed.StallCount);
        Assert.Equal(900d, closed.FrameMaximumMilliseconds, 6);
    }

    /// <summary>Statistics with no frames, no input or no draw count print null, never NaN or a made-up number.</summary>
    [Fact]
    public void ValuesThatWereNotMeasuredAreNull()
    {
        var row = ViewerTimingRows.Frames(ModelPath, ViewerTimingPlan.Idle, 10, Empty(), false);

        Assert.DoesNotContain("NaN", row, StringComparison.Ordinal);
        Assert.DoesNotContain("Infinity", row, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        Assert.Equal<string>(FrameFields, Names(root));
        foreach (var name in NullWhenUnmeasured)
        {
            Assert.Equal(JsonValueKind.Null, root.GetProperty(name).ValueKind);
        }

        Assert.False(root.GetProperty("playing").GetBoolean());
        Assert.Equal(0, root.GetProperty("frames").GetInt64());
        Assert.Equal(600, root.GetProperty("compositionTicks").GetInt64());
        Assert.Equal(0d, root.GetProperty("fpsAverage").GetDouble(), 6);
        Assert.Equal(0, root.GetProperty("stallCount").GetInt64());
        Assert.True(root.GetProperty("stallFree").GetBoolean());
    }

    /// <summary>The fly row says it was skipped and names the entry Shared lacks.</summary>
    [Fact]
    public void SkippedRowNamesTheReason()
    {
        var row = ViewerTimingRows.Skipped(ModelPath, ViewerTimingPlan.Fly, 10, ViewerTimingPlan.FlySkipReason);

        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        Assert.Equal<string>(SkippedFields, Names(root));
        Assert.Equal("fly", root.GetProperty("phase").GetString());
        Assert.Equal(10d, root.GetProperty("seconds").GetDouble(), 6);
        Assert.True(root.GetProperty("skipped").GetBoolean());
        Assert.Equal(ViewerTimingPlan.FlySkipReason, root.GetProperty("reason").GetString());
        Assert.Contains("NativeSceneCameraInput", ViewerTimingPlan.FlySkipReason, StringComparison.Ordinal);
        Assert.Contains("Missing entry", ViewerTimingPlan.FlySkipReason, StringComparison.Ordinal);
    }

    /// <summary>A failure row carries the phase that was running and the failure's type and message.</summary>
    [Fact]
    public void FailureRowCarriesTheDescribedFailure()
    {
        var failure = ViewerTimingRows.Describe(new InvalidOperationException("first line\r\nsecond \"line\""));

        var row = ViewerTimingRows.Failure(ModelPath, ViewerTimingPlan.AdoptionWarm, 0, failure);

        Assert.Equal("InvalidOperationException: first line second \"line\"", failure);
        using var document = JsonDocument.Parse(row);
        var root = document.RootElement;
        Assert.Equal<string>(FailureFields, Names(root));
        Assert.Equal("adoption-warm", root.GetProperty("phase").GetString());
        Assert.True(root.GetProperty("failed").GetBoolean());
        Assert.Equal(failure, root.GetProperty("failure").GetString());
    }

    /// <summary>Every row is one line, so the output stays one JSON object per line.</summary>
    [Fact]
    public void EveryRowIsASingleLine()
    {
        var adoption = new ViewerTimingAdoption(1, 1, true, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        string[] rows =
        [
            ViewerTimingRows.Adoption("line\nbreak.psx", ViewerTimingPlan.AdoptionCold, adoption),
            ViewerTimingRows.Frames("line\nbreak.psx", ViewerTimingPlan.Orbit, 10, Frames(60), true),
            ViewerTimingRows.Skipped(ModelPath, ViewerTimingPlan.Fly, 10, "first\r\nsecond"),
            ViewerTimingRows.Failure(ModelPath, ViewerTimingPlan.Idle, 10, "first\nsecond")
        ];

        foreach (var row in rows)
        {
            Assert.DoesNotContain('\n', row);
            Assert.DoesNotContain('\r', row);
            using var document = JsonDocument.Parse(row);
            Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
        }
    }

    private static ViewerTimingFrames Frames(double framesPerSecond, long stalls = 0) => new(
        false, 600, 601, 10.0004, framesPerSecond, 16.6672, 21.5, stalls, 1.25, 4.5, 0.9, 0.4, 0.3, 0.2,
        ViewerTimingPlan.OrbitInputEntry, 602, 598, 17.1, 33.4, 12, 1264, 648);

    private static ViewerTimingFrames Empty() => new(
        false, 0, 600, 10, 0, double.NaN, double.NaN, 0, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
        double.PositiveInfinity, null, 0, 0, double.NaN, double.NaN, null, 1264, 648);

    private static IEnumerable<string> Names(JsonElement row) =>
        row.EnumerateObject().Select(static property => property.Name);
}
