using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspRemixAuthoredFootWeightsTests(TestPaths paths)
{
    private static readonly int[] ExpectedPaddedJointIndices = [38, 39, 42, 43, 44, 0, 0, 0];
    private static readonly int[] ExpectedJointIndices = [38, 39, 42, 43, 44];

    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string SkinHash = "34AC9B1B0C34559088B6ED779FB503D3A7E0D90DE230DB4C21477F8AE939EFF0";

    [Fact]
    public void PeachAndAu5_BamFootRetainsAuthoredTriangleListAndCrossFootInfluences()
    {
        var peach = Open("at_peachsceneprt1.cut.psp");
        using var peachArchive = peach.FileSystem;
        var au5 = Open("au_5.cut.psp");
        using var au5Archive = au5.FileSystem;
        var peachEntry = Assert.Single(peach.Entries, entry =>
            entry.Crc == 0xB2B6F5AE && entry.Name.EndsWith(".skin.psp", StringComparison.OrdinalIgnoreCase));
        var au5Entry = Assert.Single(au5.Entries, entry =>
            entry.Crc == 0xB2B6F5AE && entry.Name.EndsWith(".skin.psp", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(489260, peachEntry.Offset);
        Assert.Equal(115004, peachEntry.Size);
        Assert.Equal(peachEntry.Size, au5Entry.Size);
        var data = peach.ReadEntryBytes(peachEntry);
        Assert.Equal(SkinHash, Convert.ToHexString(SHA256.HashData(data)));
        Assert.Equal(data, au5.ReadEntryBytes(au5Entry));

        // This was traced from a residual foot spike during animated rendering.
        // The two cross-foot weighted triangles are present in the source itself:
        // a six-vertex TRIANGLE LIST, not strip connectors created by conversion.
        // Preserve the authored data; this establishes neither an artist mistake
        // nor permission to cull a triangle or replace its unusual influences.
        Assert.Equal(PspGeMeshFile.Magic, U32(data, 0));
        Assert.Equal(2656u, U32(data, 0x14)); // embedded texture blob
        Assert.Equal(22976u, U32(data, 0x18));
        Assert.Equal(35780u, U32(data, 0x20)); // vertex buffer
        Assert.Equal(79224u, U32(data, 0x24));
        Assert.Equal(25632u, U32(data, 0x2C)); // GE display list
        Assert.Equal(10148u, U32(data, 0x30));
        Assert.Equal(0x1201033Au, U32(data, 0x7200)); // VTYPE: five u8 weights
        Assert.Equal(0x2A000000u, U32(data, 0x7204)); // BONEMATRIXNUMBER zero
        Assert.Equal(new uint[] { 0x0A000980, 0x0A0009C0, 0x0A000A80, 0x0A000AC0, 0x0A000B00 },
            Enumerable.Range(0, 5).Select(index => U32(data, 0x7208 + 4 * index)).ToArray());
        Assert.Equal(ExpectedJointIndices, Enumerable.Range(0, 5)
            .Select(index => (int)((U32(data, 0x7208 + 4 * index) & 0xFFFFFF) / 0x40)).ToArray());
        Assert.Equal(0x04030006u, U32(data, 0x721C)); // PRIM: triangles, six vertices

        const int firstVertex = 0x10768;
        const int stride = 22;
        Assert.Equal(Convert.FromHexString("00232FA6000000800080FFFF25C9950099FF17003D00"),
            data.AsSpan(firstVertex + 2 * stride, stride).ToArray());
        Assert.Equal(Convert.FromHexString("00232FA6000000810080FFFF25C9950099FF17003D00"),
            data.AsSpan(firstVertex + 4 * stride, stride).ToArray());
        for (var index = 0; index < 6; index++)
        {
            Assert.Equal(0xFFFF,
                BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(firstVertex + index * stride + 10)));
        }

        var parsed = PspGeMeshFile.Parse(data);
        Assert.Equal(0, parsed.Summary.PayloadOffset);
        Assert.Equal(591, parsed.Summary.PrimitiveCount);
        var sector = Assert.Single(parsed.Scene.Sectors);
        Assert.Equal(591, sector.Meshes.Length);
        var mesh = sector.Meshes[247];
        Assert.True(mesh.IsPreTriangulated);
        Assert.Equal(2, mesh.TriangleCount);
        Assert.Equal(new ushort[] { 0, 1, 2, 3, 4, 5 }, mesh.FaceIndices);
        Assert.Equal(new[]
        {
            new Vector3(-0.1875f, 5.5625f, -2.3125f),
            new Vector3(-0.1875f, 5.25f, 0.8125f),
            new Vector3(-6.4375f, 3.8125f, -1.4375f),
            new Vector3(-0.1875f, 5.5625f, -2.3125f),
            new Vector3(-6.4375f, 3.8125f, -1.4375f),
            new Vector3(0, 2.5f, -4.125f)
        }, mesh.Vertices.Select(vertex => vertex.Position).ToArray());
        Assert.All(mesh.Vertices, vertex =>
        {
            Assert.True(vertex.HasSkinData);
            Assert.True(vertex.HasColor);
            Assert.Equal(Vector4.One, vertex.Color);
        });
        AssertWeights(mesh.Vertices[0], 123, 125, 0, 0, 0);
        AssertWeights(mesh.Vertices[1], 120, 128, 0, 0, 0);
        AssertWeights(mesh.Vertices[2], 0, 35, 47, 166, 0);
        AssertWeights(mesh.Vertices[3], 123, 125, 0, 0, 0);
        AssertWeights(mesh.Vertices[4], 0, 35, 47, 166, 0);
        AssertWeights(mesh.Vertices[5], 25, 223, 0, 0, 0);
        for (var triangle = 0; triangle < 2; triangle++)
        {
            var a = mesh.Vertices[3 * triangle].Position;
            var b = mesh.Vertices[3 * triangle + 1].Position;
            var c = mesh.Vertices[3 * triangle + 2].Position;
            Assert.True(Vector3.Cross(b - a, c - a).LengthSquared() > 1);
        }

        // The same object carries a CAS sidecar, but binding these PS2-style
        // vertex references to PSP draw records is unproved. Its existence must
        // not be converted into a guessed suppression rule for PRIM 247.
        var casEntry = Assert.Single(peach.Entries, entry =>
            entry.Crc == 0xB2B6F5AE && entry.Name.Contains(".cas", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(488532, casEntry.Offset);
        Assert.Equal(724, casEntry.Size);
        var cas = CasPolyRemovalFile.Parse(peach.ReadEntryBytes(casEntry), CasPolyRemovalPlatform.Ps2);
        Assert.Equal(2u, cas.Version);
        Assert.Equal(0u, cas.RemovalMask);
        Assert.Equal(89, cas.Entries.Length);
        Assert.All(cas.Entries, entry => Assert.Equal(0x10u, entry.Mask));
        var references = cas.Entries.Cast<CasPs2PolyRemovalEntry>().Select(entry => entry.VertexReference).ToArray();
        Assert.Equal(14504, references.Min());
        Assert.Equal(22178, references.Max());
    }

    private ArchiveAssetBackend Open(string filename)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds unavailable");
        var path = Path.Combine(paths.SampleBuildsDir!, Build, "PSP_GAME", "USRDIR", "datap", "cutscenes", filename);
        Assert.SkipWhen(!File.Exists(path), "Physical Remix CUT fixture unavailable");
        var backend = ArchiveAssetBackend.TryOpenIncludingCut(path);
        Assert.NotNull(backend);
        return backend;
    }

    private static uint U32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    private static void AssertWeights(XbxVertex vertex, int w0, int w1, int w2, int w3, int w4)
    {
        Assert.Equal(ExpectedPaddedJointIndices, new[]
        {
            vertex.BoneIndex0, vertex.BoneIndex1, vertex.BoneIndex2, vertex.BoneIndex3,
            vertex.BoneIndex4, vertex.BoneIndex5, vertex.BoneIndex6, vertex.BoneIndex7
        });
        Assert.Equal(new[] { w0 / 248f, w1 / 248f, w2 / 248f, w3 / 248f, w4 / 248f, 0, 0, 0 }, new[]
        {
            vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.BoneWeight3,
            vertex.BoneWeight4, vertex.BoneWeight5, vertex.BoneWeight6, vertex.BoneWeight7
        });
    }
}