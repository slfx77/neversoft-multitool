using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspRemixLevelNodesTests(TestPaths paths)
{
    [CorpusFact]
    public void TrainingResolvesTheAuthoredGateAndRotatedSignFromItsOwnNodeArray()
    {
        var file = paths.FindSampleFile("Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)", "tr.qb");
        Assert.SkipWhen(file is null, "Remix Training node QB is not in the corpus.");
        var data = File.ReadAllBytes(file);
        var token = TestContext.Current.CancellationToken;
        var offline = PspRemixLevelNodes.Read(data, "tr", false, token);
        var online = PspRemixLevelNodes.Read(data, "tr", true, token);

        const uint signName = 0x83691B35, gateName = 0x128B4AD0;
        Assert.True(offline.TryGetValue(signName, out var sign));
        Assert.Equal("LO_forlease03", sign.SourceName);
        Assert.Equal(new Vector3(7591.512f, -108.21894f, 615.6497f), sign.Position);
        Assert.Equal(new Vector3(0, .785398f, 0), sign.AnglesRadians);
        var facing = Vector3.TransformNormal(Vector3.UnitX, sign.LocalToWorld);
        Assert.InRange(Vector3.Distance(facing, new Vector3(.7071068f, 0, -.7071068f)), 0f, .00001f);
        Assert.Equal(sign.Position, sign.LocalToWorld.Translation);
        Assert.False(online.ContainsKey(signName));

        Assert.True(offline.TryGetValue(gateName, out var gate));
        Assert.Equal("LO_YardGates02", gate.SourceName);
        Assert.Equal(new Vector3(5021.509f, .932243f, 1312.3726f), gate.Position);
        Assert.Equal(Vector3.Zero, gate.AnglesRadians);
        Assert.Equal(Matrix4x4.CreateTranslation(gate.Position), gate.LocalToWorld);
        Assert.Equal(gate, online[gateName]);
    }

    [Theory]
    [InlineData("unique", true)]
    [InlineData("duplicateName", false)]
    [InlineData("missingAngles", false)]
    [InlineData("duplicateTemplate", false)]
    [InlineData("conditionalStart", false)]
    public void RequiresOneExactInstanceAndAnUnconditionalOrdinaryTemplate(string variant, bool expected)
    {
        var data = MakeNodeQb(variant);
        var nodes = PspRemixLevelNodes.Read(data, "tr", false, TestContext.Current.CancellationToken);
        Assert.Equal(expected, nodes.TryGetValue(Key.HashLower("gate"), out var gate));
        if (expected) Assert.Null(gate!.SourceName);
    }

    private static byte[] MakeNodeQb(string variant)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        void Emit(QbTokenType token) => writer.Write((byte)token);
        void Name(string name) { Emit(QbTokenType.Name); writer.Write(Key.HashLower(name)); }
        void Field(string key, string value) { Name(key); Emit(QbTokenType.Equals); Name(value); }
        void Vector(string key)
        {
            Name(key); Emit(QbTokenType.Equals); Emit(QbTokenType.Vector);
            writer.Write(1f); writer.Write(2f); writer.Write(3f);
        }
        void Instance()
        {
            Emit(QbTokenType.StartStruct);
            Field("Name", "gate"); Vector("Pos");
            if (variant != "missingAngles") Vector("Angles");
            Name("test_template"); Emit(QbTokenType.EndStruct);
        }
        void Template()
        {
            Name("test_template"); Emit(QbTokenType.Equals); Emit(QbTokenType.StartStruct);
            Field("Class", "LevelObject"); Field("Type", "Normal"); Field("CollisionMode", "Geometry");
            if (variant == "conditionalStart") Field("CreatedFromVariable", "toggle_gate");
            else Name("CreatedAtStart");
            Emit(QbTokenType.EndStruct); Emit(QbTokenType.EndOfLine);
        }

        Name("TR_NodeArray"); Emit(QbTokenType.Equals); Emit(QbTokenType.EndOfLine);
        Emit(QbTokenType.StartArray); Instance();
        if (variant == "duplicateName") Instance();
        Emit(QbTokenType.EndArray); Emit(QbTokenType.EndOfLine);
        Template();
        if (variant == "duplicateTemplate") Template();
        Emit(QbTokenType.EndOfFile);
        return bytes.ToArray();
    }
}
