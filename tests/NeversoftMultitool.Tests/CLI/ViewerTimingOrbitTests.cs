// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.CLI;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Pins the orbit phase's synthetic camera input as a pure function of its start and the elapsed time.</summary>
public sealed class ViewerTimingOrbitTests
{
    private static readonly Vector3 Pivot = new(10f, 2f, -4f);
    private static readonly Vector3 Eye = new(13f, 5f, 0f);

    /// <summary>The turn has not begun at zero seconds.</summary>
    [Fact]
    public void StartsAtTheStartingPose()
    {
        var start = Start();

        var pose = ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 0);

        AssertClose(start.Position, pose.Position, 0.0001f);
        AssertClose(start.Forward, pose.Forward, 0.0001f);
        AssertClose(start.Up, pose.Up, 0.0001f);
        AssertClose(start.Right, pose.Right, 0.0001f);
    }

    /// <summary>One full turn takes eight seconds: a quarter turn every two.</summary>
    [Fact]
    public void TurnsAQuarterEveryTwoSecondsAboutTheUpAxis()
    {
        var start = Start();

        // The eye starts at the pivot plus (3, 3, 4); a quarter turn about +Y carries that to (4, 3, -3).
        AssertClose(new Vector3(14f, 5f, -7f), ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 2).Position, 0.001f);
        AssertClose(new Vector3(7f, 5f, -8f), ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 4).Position, 0.001f);
        AssertClose(new Vector3(6f, 5f, -1f), ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 6).Position, 0.001f);
        AssertClose(start.Position, ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 8).Position, 0.001f);
        AssertClose(start.Forward, ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 8).Forward, 0.0001f);
        Assert.Equal(Math.PI / 4, ViewerTimingOrbit.RadiansPerSecond, 12);
    }

    /// <summary>The eye stays on its circle: the same distance from the pivot at the same height, facing the pivot.</summary>
    /// <param name="elapsedSeconds">Any time into the turn, including a long run.</param>
    [Theory]
    [InlineData(0.016)]
    [InlineData(0.5)]
    [InlineData(1d)]
    [InlineData(2.75)]
    [InlineData(7.9)]
    [InlineData(100d)]
    [InlineData(12345.678)]
    [InlineData(1000000000d)]
    public void KeepsDistanceHeightAndAim(double elapsedSeconds)
    {
        var start = Start();

        var pose = ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, elapsedSeconds);

        Assert.Equal(Vector3.Distance(Eye, Pivot), Vector3.Distance(pose.Position, Pivot), 0.001f);
        Assert.Equal(Eye.Y, pose.Position.Y, 0.001f);
        AssertClose(Vector3.Normalize(Pivot - pose.Position), pose.Forward, 0.0005f);
        Assert.Equal(start.Up.Y, pose.Up.Y, 0.0005f);
        Assert.Equal(0f, Vector3.Dot(pose.Forward, pose.Up), 0.0001f);
    }

    /// <summary>The pose depends only on the inputs, so drawing more or fewer frames does not change the turn.</summary>
    [Fact]
    public void SameInputsGiveTheSamePose()
    {
        var start = Start();

        var first = ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 3.21);
        var second = ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 3.21);

        Assert.Equal(first.Position, second.Position);
        Assert.Equal(first.Forward, second.Forward);
        Assert.Equal(first.Up, second.Up);
        Assert.Equal(first.Right, second.Right);
    }

    /// <summary>Only the up axis's direction matters, and the turn follows whichever axis is given.</summary>
    [Fact]
    public void UsesTheDirectionOfTheUpAxisOnly()
    {
        var start = Start();

        var unit = ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, 1.5);
        var scaled = ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY * 37f, 1.5);
        var aboutZ = ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitZ, 1.5);

        AssertClose(unit.Position, scaled.Position, 0.0001f);
        AssertClose(unit.Forward, scaled.Forward, 0.0001f);
        Assert.Equal(Eye.Z, aboutZ.Position.Z, 0.001f);
        Assert.Equal(Vector3.Distance(Eye, Pivot), Vector3.Distance(aboutZ.Position, Pivot), 0.001f);
    }

    /// <summary>A missing pose, a time that is not finite and an axis without a direction are rejected.</summary>
    [Fact]
    public void RejectsInputsThatDefineNoTurn()
    {
        var start = Start();

        Assert.Throws<ArgumentNullException>(() => ViewerTimingOrbit.PoseAt(null!, Pivot, Vector3.UnitY, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, double.PositiveInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.UnitY, double.NegativeInfinity));
        Assert.Throws<ArgumentOutOfRangeException>(() => ViewerTimingOrbit.PoseAt(start, Pivot, Vector3.Zero, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ViewerTimingOrbit.PoseAt(start, Pivot, new Vector3(float.NaN, 1f, 0f), 1));
    }

    private static CameraPose Start() => CameraPose.LookAt(Eye, Pivot, Vector3.UnitY);

    private static void AssertClose(Vector3 expected, Vector3 actual, float tolerance) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"Expected {expected}, got {actual}.");
}
