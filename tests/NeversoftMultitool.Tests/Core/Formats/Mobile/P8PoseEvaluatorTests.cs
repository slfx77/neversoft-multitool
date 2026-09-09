using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8PoseEvaluatorTests
{
    // Independent source-equation results; unequal radii also distinguish
    // polar interpolation from interpolated Cartesian endpoint coordinates.
    [Theory]
    [InlineData(0, 54300, 54375)]
    [InlineData(1, 33600, 83037)]
    [InlineData(2, 58937, 25062)]
    [InlineData(3, 0, 102400)]
    [InlineData(4, 51200, 0)]
    [InlineData(5, 25600, 51200)]
    [InlineData(6, 12800, 76800)]
    [InlineData(7, 38400, 25600)]
    [InlineData(8, -54300, -54375)]
    [InlineData(9, -83038, 33600)]
    [InlineData(10, 25062, -58938)]
    [InlineData(11, 0, 102400)]
    [InlineData(12, 51200, 0)]
    [InlineData(13, 25600, 51200)]
    [InlineData(14, 12800, 76800)]
    [InlineData(15, 38400, 25600)]
    public void AllSelectorsPreserveNativePolarCartesianEaseHoldAndAngleWrap(int selector, int x, int y)
    {
        var data = Fixture(selector);
        var evaluated = P8PoseEvaluator.Evaluate(data, 3, 32768, token: TestContext.Current.CancellationToken);
        Assert.Equal(128, evaluated.Fraction256);
        Assert.Equal(new P8JointPosition(0, x, y), evaluated.PositionsQ8[0]);
        Assert.Equal((0, 1), (evaluated.FirstKeyIndex, evaluated.NextKeyIndex));
        var reflected = P8PoseEvaluator.Evaluate(data, 3, 32768, true, TestContext.Current.CancellationToken);
        for (var index = 0; index < 25; index++)
        {
            Assert.Equal(-evaluated.PositionsQ8[index].X, reflected.PositionsQ8[index].X);
            Assert.Equal(evaluated.PositionsQ8[index].Y, reflected.PositionsQ8[index].Y);
        }
    }

    [Fact]
    public void CartesianSignedDifferenceShiftsBeforePhaseMultiply()
    {
        var data = Fixture(5, 1, 2, 3, 4);
        var pose = P8PoseEvaluator.Evaluate(data, 3, 32768, token: TestContext.Current.CancellationToken);
        Assert.Equal(new P8JointPosition(0, 19, 1328), pose.PositionsQ8[0]);
    }

    [Fact]
    public void ModeZeroWrapAndModeTwoClampPreserveExactKeysAndUndefinedIntervals()
    {
        var data = Fixture(0);
        Assert.Equal(0, P8PoseEvaluator.Evaluate(data, 3, int.MinValue, token: TestContext.Current.CancellationToken).Phase);
        Assert.Equal(65535, P8PoseEvaluator.Evaluate(data, 3, int.MaxValue, token: TestContext.Current.CancellationToken).Phase);
        var looping = data with
        {
            Clips =
            [
                data.Clips[0] with
                {
                    Mode = 0,
                    Keys =
                    [
                        data.Clips[0].Keys[0],
                        data.Clips[0].Keys[1] with { Phase = 32767, Selectors = data.Clips[0].Keys[0].Selectors }
                    ]
                }
            ]
        };
        var wrapped = P8PoseEvaluator.Evaluate(looping, 3, -1, token: TestContext.Current.CancellationToken);
        Assert.Equal((65535, 1, 0, 256),
            (wrapped.Phase, wrapped.FirstKeyIndex, wrapped.NextKeyIndex, wrapped.Fraction256));
        var authored = P8PoseFile.Parse(P8PoseFileTests.Fixture(), 57, 5, 28, TestContext.Current.CancellationToken).Data;
        Assert.Equal(2, P8PoseEvaluator.Evaluate(authored, 3, 32767, token: TestContext.Current.CancellationToken).NextKeyIndex);
        var error = Assert.Throws<InvalidDataException>(() => P8PoseEvaluator.Evaluate(authored, 3, 65535, token: TestContext.Current.CancellationToken));
        Assert.Contains("zero denominator", error.Message);
        Assert.Equal([0, 32767, 65535, 29125, 29125], authored.Clips[0].Keys.Select(key => key.Phase));
        Assert.Throws<InvalidDataException>(() =>
            P8PoseEvaluator.Evaluate(data with { Clips = [data.Clips[0] with { Mode = 1 }] }, 3, 0, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void BadSelectedReferencesAndCancellationReject()
    {
        var data = Fixture(0);
        Assert.Throws<InvalidDataException>(() => P8PoseEvaluator.Evaluate(data, 255, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => P8PoseEvaluator.Evaluate(data with { Poses = [] }, 3, 0, token: TestContext.Current.CancellationToken));
        var invalid = data with
        {
            Clips =
            [
                data.Clips[0] with { Keys = [data.Clips[0].Keys[0] with { Selectors = [] }, data.Clips[0].Keys[1]] }
            ]
        };
        Assert.Throws<InvalidDataException>(() => P8PoseEvaluator.Evaluate(invalid, 3, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            P8PoseEvaluator.Evaluate(data, 3, 0, token: new CancellationToken(true)));
    }

    [Theory]
    [InlineData(3, 2)]
    [InlineData(8, 3)]
    [InlineData(10, 3)]
    [InlineData(16, 4)]
    public void NativeNewtonEstimateIsNotReplacedByFloorSqrt(int value, int expected)
    {
        Assert.Equal(expected, P8PoseMath.Root(value));
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 0, 1440)]
    [InlineData(0, -1, 2880)]
    [InlineData(-1, 0, 4320)]
    public void NativeDirectionQuadrants(int x, int y, int expected)
    {
        Assert.Equal(expected, P8PoseMath.Angle16(x, y));
    }

    internal static P8PoseData Fixture(int selector, int firstAngle = 0, int secondAngle = 90, int firstRadius = 256,
        int secondRadius = 128)
    {
        var data = P8PoseFile.Parse(P8PoseFileTests.Fixture(), 57, 5, 28).Data;
        var poses = data.Poses.Select((pose, index) => pose with
        {
            Joints = pose.Joints.Select(joint => joint.AngleDegrees == null
                ? joint
                : joint with
                {
                    AngleDegrees = (joint.Joint, index) switch
                    {
                        (0, 0) => firstAngle,
                        (0, _) => secondAngle,
                        _ => 0
                    },
                    RadialNormalized256 = (joint.Joint, index) switch
                    {
                        (0, 0) => firstRadius,
                        (0, _) => secondRadius,
                        _ => 0
                    }
                }).ToArray()
        }).ToArray();
        var selectors = data.JointDefinitions.Where(joint => joint.Mirror == -1)
            .Select(joint => new P8PoseSelector(joint.Index, selector, selector & 7, (selector & 8) != 0)).ToArray();
        var clip = data.Clips[0] with
        {
            Mode = 2,
            KeyCount = 2,
            Keys = [new P8PoseKey(0, 5, 0, 0, "", selectors), new P8PoseKey(1, 21, 1, 65535, "", [])]
        };
        return data with
        {
            Poses = poses,
            Clips = [clip],
            ClipReferences = [new P8PoseClipReference(3, 0, clip.Offset)]
        };
    }
}