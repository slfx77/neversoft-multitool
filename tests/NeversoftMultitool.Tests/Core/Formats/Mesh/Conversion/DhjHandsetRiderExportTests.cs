// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Export;
using Xunit;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class DhjHandsetRiderExportTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AcceptsAnObservedLimitMissForEitherPlaybackChannel(bool positionsMiss)
    {
        var position = Position(positionsMiss ? 0.0006 : 0.0004, positionsMiss);
        var normal = Normal(positionsMiss ? 0.08 : 0.2, !positionsMiss);

        DhjHandsetRiderExport.RequireMeasuredPlayback(Source("race"), new ModelFidelityReport([position, normal]),
            TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("direct-geometry-saved-position-exceeded", ModelFidelityOutcome.Degraded, null)]
    [InlineData("direct-geometry-saved-position-exceeded", ModelFidelityOutcome.Degraded, 0.0005)]
    [InlineData("direct-geometry-position-sample-pending", ModelFidelityOutcome.Degraded, 0.0006)]
    [InlineData("direct-geometry-position-sampled", ModelFidelityOutcome.Degraded, 0.0006)]
    [InlineData("direct-geometry-saved-position-exceeded", ModelFidelityOutcome.Metadata, 0.0006)]
    public void RefusesARowWithoutTheCompletedExceededMeasurement(string reason, ModelFidelityOutcome outcome,
        double? measuredError)
    {
        var position = new ModelFidelityRow(new SceneElementRef(SceneElementKind.Animation, 0),
            "geometry/native-position", outcome, reason, "Position result",
            new ModelFidelityBounds("position", "m", 0.0005, measuredError));
        var fidelity = new ModelFidelityReport([position, Normal(0.08, false)]);

        var failure = Assert.Throws<InvalidDataException>(() => DhjHandsetRiderExport.RequireMeasuredPlayback(
            Source("race"), fidelity, TestContext.Current.CancellationToken));
        Assert.Contains("'race'", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesAnExceededRowWithAnUnrelatedErrorUnit()
    {
        var position = new ModelFidelityRow(new SceneElementRef(SceneElementKind.Animation, 0),
            "geometry/native-position", ModelFidelityOutcome.Degraded, "direct-geometry-saved-position-exceeded",
            "Position result", new ModelFidelityBounds("angle", "deg", 0.1, 0.2));
        var fidelity = new ModelFidelityReport([position, Normal(0.08, false)]);

        Assert.Throws<InvalidDataException>(() => DhjHandsetRiderExport.RequireMeasuredPlayback(
            Source("race"), fidelity, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RequiresBothChannelsForEveryActionIndex()
    {
        var fidelity = new ModelFidelityReport([Position(0.0006, true), Normal(0.08, false), Position(0.0004, false, 1)]);

        var failure = Assert.Throws<InvalidDataException>(() => DhjHandsetRiderExport.RequireMeasuredPlayback(
            Source("race", "tutorial"), fidelity, TestContext.Current.CancellationToken));
        Assert.Contains("normal direction", failure.Message, StringComparison.Ordinal);
        Assert.Contains("'tutorial'", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesACanceledExportEvenWhenItsMeasurementsAreComplete()
    {
        var fidelity = new ModelFidelityReport([Position(0.0006, true), Normal(0.08, false)]);
        Assert.Throws<OperationCanceledException>(() => DhjHandsetRiderExport.RequireMeasuredPlayback(
            Source("race"), fidelity, new CancellationToken(canceled: true)));
    }

    private static SharedModelDocument Source(params string[] clips) =>
        new("dhj-fixture", "rider", [new SceneDefinition("rider", [0])], [new SceneNode("root", Matrix4x4.Identity)], [],
            animations: clips.Select(static name => new SceneAnimation(name, [],
                transformTracks: [new SceneTransformTrack(0, SceneTransformProperty.Translation, [0f, 1f],
                    [0f, 0f, 0f, 1f, 0f, 0f])], durationSeconds: 1)));

    private static ModelFidelityRow Position(double observed, bool exceeded, int clip = 0) =>
        new(new SceneElementRef(SceneElementKind.Animation, clip), "geometry/native-position",
            exceeded ? ModelFidelityOutcome.Degraded : ModelFidelityOutcome.Approximated,
            exceeded ? "direct-geometry-saved-position-exceeded" : "direct-geometry-position-sampled",
            "Position result", new ModelFidelityBounds("position", "m", 0.0005, observed));

    private static ModelFidelityRow Normal(double observed, bool exceeded) =>
        new(new SceneElementRef(SceneElementKind.Animation, 0), "geometry/native-normal",
            exceeded ? ModelFidelityOutcome.Degraded : ModelFidelityOutcome.Approximated,
            exceeded ? "direct-geometry-saved-normal-exceeded" : "direct-geometry-normal-sampled",
            "Normal result", new ModelFidelityBounds("angle", "deg", 0.1, observed));
}
