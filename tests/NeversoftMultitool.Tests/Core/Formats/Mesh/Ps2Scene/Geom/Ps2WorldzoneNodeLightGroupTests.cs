// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Ps2WorldzoneNodeLightGroupTests(TestPaths paths)
{
    [CorpusFact]
    public void OriginalSantaMonicaFacadeUsesOutdoorWhileInteriorCeilingAndCoasterGlowUseIndoor()
    {
        const string game = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original THAW PS2 install unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(game), "DATAP/worlds/worldzones/z_sm/z_sm.pak.ps2");
        Assert.SkipUnless(File.Exists(path), "Original Santa Monica WorldZone unavailable.");
        var bytes = File.ReadAllBytes(path);
        Ps2WorldzoneQbObjectResolver.ResolveLevelGeometryGates(bytes, PakArchive.GetTypedEntries(bytes),
            out var groups, TestContext.Current.CancellationToken);
        // Original 003A11E0 main-MDL leaves 2299/2860, 2373, 35 and 0 respectively.
        Assert.Equal(Key.HashLower("outdoor"), groups[0xC23C7C7D]); // Z_SM_PierRampBuilding02
        Assert.Equal(Key.HashLower("outdoor"), groups[0x6BC77FDD]); // CourthousePlanterCourthouse01
        Assert.Equal(Key.HashLower("indoor"), groups[0x3D7EB5DC]);  // CAS_g_t_dt_walls_ceiling02
        Assert.Equal(Key.HashLower("indoor"), groups[0x7B03D3E8]);  // NightOn_09_PacParkCoaster_Lights_01_Glow20
    }

    [Fact]
    public void InheritedAndExplicitGroupsAgreeAcrossDuplicatesAndConflictsKeepTheirValidActivationGates()
    {
        var template = Struct(Field("class", "levelgeometry"), Field("lightgroup", "indoor"));
        var inherited = Struct(Name("template"), Field("name", "inherited"));
        var overridden = Struct(Name("template"), Field("name", "overridden"), Field("lightgroup", "unlisted_group"));
        var conflict = Struct(Name("template"), Field("name", "conflict"));
        var conflictAgain = Struct(Field("class", "levelgeometry"), Field("name", "conflict"));
        var badValue = Struct(Name("template"), Field("name", "bad_value"),
            [.. Name("lightgroup"), (byte)T.Equals, (byte)T.Integer, 1, 0, 0, 0]);
        var badStruct = Struct(Name("template"), Field("name", "bad_struct"), Field("lightgroup", "one"),
            Field("lightgroup", "two"));
        byte[] qb =
        [
            .. Name("template"), (byte)T.Equals, .. template, (byte)T.EndOfLine,
            .. Name("Z_TEST_NodeArray"), (byte)T.Equals, (byte)T.StartArray, .. inherited, .. inherited,
            .. overridden, .. conflict, .. conflictAgain, .. badValue, .. badStruct,
            .. Struct(Name("template"), Field("name", "bad_struct")), (byte)T.EndArray, (byte)T.EndOfLine,
            .. Name("unrelated_array"), (byte)T.Equals, (byte)T.StartArray,
            .. Struct(Name("template"), Field("name", "unrelated")), (byte)T.EndArray, (byte)T.EndOfLine, (byte)T.EndOfFile
        ];
        var entry = new ArchiveEntry { Name = "z_test.qb.ps2", Size = qb.Length };
        var gates = Ps2WorldzoneQbObjectResolver.ResolveLevelGeometryGates(qb,
            [(Ps2WorldzoneQbObjectResolver.NodeQbTypeHash, entry)], out var groups, TestContext.Current.CancellationToken);
        Assert.Equal(Key.HashLower("indoor"), groups[Key.HashLower("inherited")]);
        Assert.Equal(Key.HashLower("unlisted_group"), groups[Key.HashLower("overridden")]);
        Assert.Equal(2, groups.Count);
        Assert.True(gates.ContainsKey(Key.HashLower("conflict")));
        Assert.True(gates.ContainsKey(Key.HashLower("bad_value")));
        Assert.True(gates.ContainsKey(Key.HashLower("bad_struct")));
    }

    private static byte[] Name(string name)
    {
        var bytes = new byte[5];
        bytes[0] = (byte)T.Name;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(1), Key.HashLower(name));
        return bytes;
    }

    private static byte[] Field(string key, string name) => [.. Name(key), (byte)T.Equals, .. Name(name)];

    private static byte[] Struct(params byte[][] members) =>
        [(byte)T.StartStruct, .. members.SelectMany(static member => member), (byte)T.EndStruct];
}
