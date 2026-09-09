using System.Numerics;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspNativePoseAnimationTests
{
    private static readonly int[] ExpectedNodeIndices = [3, 7];

    [Theory]
    [InlineData(0f)]
    [InlineData(.000001f)]
    public void RawObaComponentsAndSignSurvivePortableIdentityCanonicalization(float x)
    {
        SkaBoneTrack Track(Vector3 raw)
        {
            return new SkaBoneTrack
            {
                BoneIndex = 0,
                RotationKeys = [new SkaRotationKey(0, Quaternion.Identity)],
                TranslationKeys = [new SkaTranslationKey(0, Vector3.Zero)],
                SourceRotationTicks = [0],
                SourceTranslationTicks = [0],
                SourceRotationWNegative = [true],
                SourceRotationComponents = [raw]
            };
        }

        var rig = new Ps2Skeleton
        {
            Version = 2,
            Flags = 0,
            Bones =
            [
                new Ps2Bone
                {
                    NameChecksum = 1, ParentChecksum = 0, ParentIndex = -1, FlipChecksum = 0,
                    LocalRotation = Quaternion.Identity, LocalTranslation = Vector3.Zero,
                    InverseBindMatrix = Matrix4x4.Identity
                }
            ]
        };
        var animation = new SkaAnimation
        {
            Version = 1,
            Flags = 0x06919000,
            Duration = 1,
            BoneTracks = [Track(Vector3.Zero)]
        };
        var pose = PspNativePoseAnimation.Create(animation, rig, Track(new Vector3(x, 0, 0)),
            new PspCutAnimationCatalog.Segment(0, 0, 1), null, null);
        var json = pose.ToJson([0]);
        Assert.Equal(1f, json["bones"]![0]!["q"]![3]!.GetValue<float>()); // compressed shortcut
        Assert.Equal(-x, json["world"]!["q"]![0]!.GetValue<float>());
        Assert.Equal(-1f, json["world"]!["q"]![3]!.GetValue<float>()); // OBA sign survives
        Near(Matrix(new Quaternion(-x, 0, 0, -1), Vector3.Zero), pose.Evaluate(0)[0]);
    }

    private static JsonObject Descriptor()
    {
        return JsonNode.Parse("""
                              {"version":1,"clock":"remix_segment_float32","startTime":0,"endTime":2,
                               "nodes":[3,7],"parents":[-1,0],
                               "bones":[
                                {"profile":"compressed","qTicks":[0,60],"q":[0,0,0.8,-0.8,0.3,0,0,0.2],"tTicks":[10,20],"t":[1,2,3,4,6,8]},
                                {"profile":"compressed","qTicks":[],"q":[],"tTicks":[0],"t":[0,4,0]}],
                               "world":{"profile":"float_components","qTicks":[0],"q":[0,0,0,1],"tTicks":[0],"t":[0,0,0]}}
                              """)!.AsObject();
    }

    [Fact]
    public void ExactAndHeldEndpointsAreAffineButInteriorsAreNormalized()
    {
        var pose = PspNativePoseAnimation.FromJson(Descriptor(), 8, out var nodes);
        Assert.Equal(ExpectedNodeIndices, nodes);
        var a = new Quaternion(0, 0, .8f, -.8f);
        var b = new Quaternion(.3f, 0, 0, .2f);
        Near(Matrix(a, new Vector3(1, 2, 3)), pose.Evaluate(0)[0]);
        Near(Matrix(b, new Vector3(4, 6, 8)), pose.Evaluate(1)[0]);
        Near(Matrix(b, new Vector3(4, 6, 8)), pose.Evaluate(9)[0]);
        Near(Matrix(Quaternion.Normalize(a - b), new Vector3(4, 6, 8)), pose.Evaluate(.5)[0]);
        Assert.True(Math.Abs(pose.Evaluate(0)[0].GetDeterminant() - 1) > .5);
        Assert.InRange(Math.Abs(pose.Evaluate(.5)[0].GetDeterminant() - 1), 0, 1e-6);
        Near(Matrix4x4.CreateTranslation(0, 4, 0), pose.Evaluate(0)[1]);
        // Immediate float neighbors are interior, not an epsilon endpoint hold.
        Assert.InRange(Math.Abs(pose.Evaluate(MathF.BitDecrement(1))[0].GetDeterminant() - 1), 0, 1e-6);
        Near(pose.Evaluate(1)[0], pose.Evaluate(MathF.BitIncrement(1))[0]);
    }

    [Fact]
    public void Tick63IsNotAnExactKeyAtItsRoundedSecondsValue()
    {
        var json = Descriptor();
        json["bones"]![0]!["qTicks"] = new JsonArray(0, 63);
        var pose = PspNativePoseAnimation.FromJson(json, 8, out _);
        var seconds = 63 / 60f;
        Assert.True(seconds * 60f < 63);
        Assert.InRange(Math.Abs(pose.Evaluate(seconds)[0].GetDeterminant() - 1), 0, 1e-6);
        Near(Matrix(new Quaternion(.3f, 0, 0, .2f), new Vector3(4, 6, 8)),
            pose.Evaluate(MathF.BitIncrement(seconds))[0]);
    }

    [Fact]
    public void BeforeFirstRulesDifferForCompressedTranslationAndOba()
    {
        var json = Descriptor();
        json["bones"]![0]!["qTicks"] = new JsonArray(10, 20);
        json["world"]!["tTicks"] = new JsonArray(10, 20);
        json["world"]!["t"] = new JsonArray(10f, 0f, 0f, 20f, 0f, 0f);
        var pose = PspNativePoseAnimation.FromJson(json, 8, out _);
        Near(Matrix(new Quaternion(.3f, 0, 0, .2f), new Vector3(21, 2, 3)), pose.Evaluate(0)[0]);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("nodes")]
    [InlineData("parents")]
    [InlineData("clock")]
    [InlineData("ticks")]
    [InlineData("world")]
    [InlineData("values")]
    public void InvalidDescriptorIsNotSilentlyTreatedAsPortable(string field)
    {
        var json = Descriptor();
        switch (field)
        {
            case "version": json["version"] = 2; break;
            case "nodes": json["nodes"] = new JsonArray(3, 3); break;
            case "parents": json["parents"] = new JsonArray(-1, 1); break;
            case "clock": json["clock"] = "script"; break;
            case "ticks": json["bones"]![0]!["qTicks"] = new JsonArray(0, 16384); break;
            case "world": json["world"]!["qTicks"] = new JsonArray(); break;
            case "values": json["bones"]![0]!["q"] = new JsonArray(0); break;
        }

        Assert.Throws<InvalidDataException>(() => PspNativePoseAnimation.FromJson(json, 8, out _));
    }

    [Fact]
    public void RoundTripCopiesInputAndRejectsNonfiniteEvaluation()
    {
        var json = Descriptor();
        var pose = PspNativePoseAnimation.FromJson(json, 8, out var nodes);
        var expected = pose.Evaluate(.2);
        json["bones"]![0]!["q"]![0] = 42;
        var roundTrip = PspNativePoseAnimation.FromJson(pose.ToJson(nodes), 8, out var retained);
        Assert.Equal(nodes, retained);
        Assert.Equal(expected, roundTrip.Evaluate(.2));
        Assert.Throws<InvalidDataException>(() => roundTrip.Evaluate(double.NaN));
        Assert.Throws<InvalidDataException>(() => roundTrip.Evaluate(double.PositiveInfinity));
    }

    [Fact]
    public void SegmentCanHoldLastKeyBeyondTheIntegerPacketDomain()
    {
        var json = Descriptor();
        json["startTime"] = 1000f;
        json["endTime"] = 1001f;
        var pose = PspNativePoseAnimation.FromJson(json, 8, out _);
        Near(Matrix(new Quaternion(.3f, 0, 0, .2f), new Vector3(4, 6, 8)), pose.Evaluate(.5)[0]);
        json["endTime"] = float.MaxValue;
        Assert.Throws<InvalidDataException>(() => PspNativePoseAnimation.FromJson(json, 8, out _));
    }

    private static Matrix4x4 Matrix(Quaternion q, Vector3 t)
    {
        var result = Matrix4x4.CreateFromQuaternion(q);
        result.Translation = t;
        return result;
    }

    private static void Near(Matrix4x4 expected, Matrix4x4 actual)
    {
        foreach (var point in new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            Assert.InRange(Vector3.Distance(Vector3.Transform(point, expected), Vector3.Transform(point, actual)), 0,
                2e-6f);
        }
    }
}