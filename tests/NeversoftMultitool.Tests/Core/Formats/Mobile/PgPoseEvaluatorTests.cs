using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgPoseEvaluatorTests
{
    // Independent source equations: unequal radii distinguish endpoint blending
    // from polar interpolation, and the negative quadrants expose PG rounding.
    [Theory]
    [InlineData(0, 54119, 54119)]
    [InlineData(1, 33417, 82888)]
    [InlineData(2, 58640, 24900)]
    [InlineData(3, 0, 102144)]
    [InlineData(4, 50944, 0)]
    [InlineData(5, 25600, 51072)]
    [InlineData(6, 12800, 76608)]
    [InlineData(7, 38400, 25536)]
    [InlineData(8, -54119, -54194)]
    [InlineData(9, -82277, 34900)]
    [InlineData(10, 23842, -59137)]
    [InlineData(11, 0, 102144)]
    [InlineData(12, 50944, 0)]
    [InlineData(13, 25600, 51072)]
    [InlineData(14, 12800, 76608)]
    [InlineData(15, 38400, 25536)]
    public void EverySelectorPreservesRoundedPolarCartesianEaseHoldAndAngleWrap(int selector, int x, int y)
    {
        var data = Fixture(selector);
        var result = PgPoseEvaluator.Sample(data, 0, 32768, token: TestContext.Current.CancellationToken);
        Assert.Equal((0, 1, 128, 25, 23), (result.FirstKeyIndex, result.NextKeyIndex, result.Fraction256,
            result.PositionsQ8.Count, result.Decisions.Count));
        Assert.Equal(new PgJointPosition(0, x, y), result.PositionsQ8[0]);
        Assert.Equal(new PgJointPosition(2, 0, 0), result.PositionsQ8[2]);
        var mirrored = PgPoseEvaluator.Sample(data, 0, 32768, true, TestContext.Current.CancellationToken);
        for (var i = 0; i < 25; i++)
        {
            Assert.Equal((-result.PositionsQ8[i].X, result.PositionsQ8[i].Y),
                (mirrored.PositionsQ8[i].X, mirrored.PositionsQ8[i].Y));
        }
    }

    [Fact]
    public void CartesianDeltaRoundsBeforeFractionMultiplicationAndSelectorsStartWithHighNibble()
    {
        var data = Fixture(5, 1, 2, 3, 4);
        var result = PgPoseEvaluator.Sample(data, 0, 32768, token: TestContext.Current.CancellationToken);
        Assert.Equal(new PgJointPosition(0, 20, 1453), result.PositionsQ8[0]);
        var clip = data.Clips[0];
        data = data with
        {
            Clips =
            [
                clip with { Keys = [clip.Keys[0] with { Selectors = "a5" + new string('3', 22) }, clip.Keys[1]] }
            ]
        };
        result = PgPoseEvaluator.Sample(data, 0, 32768, token: TestContext.Current.CancellationToken);
        Assert.Equal((10, 5, 3),
            (result.Decisions[0].Selector, result.Decisions[1].Selector, result.Decisions[^1].Selector));
        Assert.Equal(24, result.Decisions[^1].Joint);
    }

    [Fact]
    public void AuthoredOrderUsesFractionBitAndLastMatchingTransition()
    {
        var data = Fixture(0) with
        {
            OrderTransitions = [new PgBodyOrderTransitions(0, [[0, 1], [1, 0]])]
        };
        Assert.Equal((0, 1), Order(16384));
        Assert.Equal((1, 0), Order(32768));

        (int, int) Order(int phase)
        {
            var pose = PgPoseEvaluator.Sample(data, 0, phase);
            return (pose.OrderKey, pose.OrderIndex);
        }

        data = data with { OrderTransitions = [new PgBodyOrderTransitions(0, [[0, 1], [0, 0]])] };
        Assert.Equal(0, PgPoseEvaluator.Sample(data, 0, 0, token: TestContext.Current.CancellationToken).OrderIndex);
    }

    [Fact]
    public void NativeModesPreserveKeyOrderClampingWrappingAndUndefinedFinalInterval()
    {
        var data = Fixture(0);
        Assert.Equal(0, PgPoseEvaluator.Sample(data, 0, int.MinValue, token: TestContext.Current.CancellationToken).Phase);
        Assert.Equal(65535, PgPoseEvaluator.Sample(data, 0, int.MaxValue, token: TestContext.Current.CancellationToken).Phase);
        var loop = data with
        {
            Clips =
            [
                data.Clips[0] with
                {
                    Mode = 0,
                    Keys =
                    [
                        data.Clips[0].Keys[0],
                        data.Clips[0].Keys[1] with { Phase = 32767, Selectors = new string('0', 24) }
                    ]
                }
            ]
        };
        var wrapped = PgPoseEvaluator.Sample(loop, 0, -1, token: TestContext.Current.CancellationToken);
        Assert.Equal((65535, 1, 0, 256, true, 1), (wrapped.Phase, wrapped.FirstKeyIndex, wrapped.NextKeyIndex,
            wrapped.Fraction256, wrapped.Wrap, wrapped.OrderKey));
        var undefined = loop with
        {
            Clips =
            [
                loop.Clips[0] with
                {
                    Keys = [loop.Clips[0].Keys[0], loop.Clips[0].Keys[1] with { Phase = 65535 }]
                }
            ]
        };
        var error = Assert.Throws<InvalidDataException>(() => PgPoseEvaluator.Sample(undefined, 0, 65535, token: TestContext.Current.CancellationToken));
        Assert.Contains("zero denominator", error.Message);
        Assert.Equal(0, PgPoseEvaluator.Sample(undefined, 0, 65536, token: TestContext.Current.CancellationToken).Phase);
        var authored = PgBodyFile.Parse(PgBodyFileTests.Fixture(), 95, 8, 36, TestContext.Current.CancellationToken).Data;
        Assert.Equal(1, PgPoseEvaluator.Sample(authored, 0, 32768, token: TestContext.Current.CancellationToken).NextKeyIndex);
        Assert.Throws<InvalidDataException>(() => PgPoseEvaluator.Sample(authored, 0, 65535, token: TestContext.Current.CancellationToken));
        Assert.Equal([0, 65535, 29125, 29125], authored.Clips[0].Keys.Select(key => key.Phase));
        Assert.Throws<InvalidDataException>(() =>
            PgPoseEvaluator.Sample(data with { Clips = [data.Clips[0] with { Mode = 1 }] }, 0, 0, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void InvalidInventoriesReferencesAndCancellationAreControlled()
    {
        var data = Fixture(0);
        Assert.Throws<InvalidDataException>(() => PgPoseEvaluator.Sample(data, -1, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => PgPoseEvaluator.Sample(data with { Poses = [] }, 0, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => PgPoseEvaluator.Sample(data with { Orders = [] }, 0, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            PgPoseEvaluator.Sample(data with { Clips = [data.Clips[0], data.Clips[0]] }, 0, 0, token: TestContext.Current.CancellationToken));
        var clip = data.Clips[0];
        Assert.Throws<InvalidDataException>(() => PgPoseEvaluator.Sample(data with
        {
            Clips = [clip with { Keys = [clip.Keys[0] with { Selectors = "g" + new string('0', 23) }, clip.Keys[1]] }]
        }, 0, 0, token: TestContext.Current.CancellationToken));
        var joints = data.Joints.ToArray();
        joints[1] = joints[1] with { Parent = 1 };
        Assert.Throws<InvalidDataException>(() => PgPoseEvaluator.Sample(data with { Joints = joints }, 0, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() =>
            PgPoseEvaluator.Sample(data, 0, 0, token: new CancellationToken(true)));
    }

    [Theory]
    [InlineData(-136, -711, -737)]
    [InlineData(-135, -724, -725)]
    [InlineData(-134, -737, -712)]
    [InlineData(-46, -737, 711)]
    [InlineData(-45, -725, 724)]
    [InlineData(-44, -712, 737)]
    [InlineData(-1, -18, 1024)]
    [InlineData(0, 0, 1024)]
    [InlineData(1, 17, 1024)]
    [InlineData(44, 711, 737)]
    [InlineData(45, 724, 724)]
    [InlineData(46, 737, 711)]
    [InlineData(134, 737, -712)]
    [InlineData(135, 724, -725)]
    [InlineData(136, 711, -737)]
    public void RoundedNativePolynomialPreservesStrictQuadrants(int angle, int sin, int cos)
    {
        Assert.Equal((sin, cos), (PgPoseMath.Sin(angle), PgPoseMath.Cos(angle)));
    }

    [Fact]
    public void NativeSignedShiftDivisionAndNewtonEstimateArePreserved()
    {
        Assert.Equal(-1, PgPoseMath.Truncate8(-257));
        Assert.Equal(0, PgPoseMath.Truncate8(-255));
        Assert.Equal(8388608, PgPoseMath.Truncate8(int.MinValue));
        Assert.Equal(int.MinValue, PgPoseMath.Divide(int.MinValue, -1));
        Assert.Equal(2, PgPoseMath.Root(3));
        Assert.Equal(3, PgPoseMath.Root(8));
        Assert.Equal(4320, PgPoseMath.Angle16(-1, 0));
    }

    internal static PgBodyData Fixture(int selector, int firstAngle = 0, int secondAngle = 64, int firstRadial = 255,
        int secondRadial = 128)
    {
        var data = PgBodyFile.Parse(PgBodyFileTests.Fixture(), 95, 8, 36).Data;
        var poses = data.Poses.Select((pose, index) => pose with
        {
            Codes = pose.Codes.Select(code => code with
            {
                Angle = (code.Joint, index) switch
                {
                    (0, 0) => firstAngle,
                    (0, _) => secondAngle,
                    _ => 0
                },
                Radial = (code.Joint, index) switch
                {
                    (0, 0) => firstRadial,
                    (0, _) => secondRadial,
                    _ => 0
                }
            }).ToArray()
        }).ToArray();
        var clip = data.Clips[0] with
        {
            Mode = 2,
            Keys =
            [
                new PgBodyKey(0, 5, 0, 0, new string("0123456789abcdef"[selector], 24)),
                new PgBodyKey(1, 21, 1, 65535, "")
            ]
        };
        return data with
        {
            Poses = poses,
            Clips = [clip],
            ClipOffsets = [clip.Offset],
            OrderTransitions = [new PgBodyOrderTransitions(0, [])]
        };
    }
}