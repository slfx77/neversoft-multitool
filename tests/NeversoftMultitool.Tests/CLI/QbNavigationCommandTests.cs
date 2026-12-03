// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Script;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class QbNavigationCommandTests(TestPaths paths)
{
    private const string ThawPs2 = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string ThawGameCube = "Tony Hawk's American Wasteland (2005-8-22, GC - Final)";
    private const string Ps2Zone = "DATAP/worlds/worldzones/z_at_navmesh/z_at_navmesh.pak";
    private static readonly int[] FirstTriangle = [0, 1, 2];

    [CorpusFact]
    public async Task ReadsTheSameRetailMeshFromPackedPs2AndLooseGameCubeData()
    {
        var pack = RetailPath(ThawPs2, Ps2Zone + ".ps2");
        var loose = RetailPath(ThawPs2, Ps2Zone + "/00000310.nav");
        var bigEndian = RetailPath(ThawGameCube,
            "worlds/worldzones/z_at_navmesh/z_at_navmesh.apk/worlds/worldzones/z_at_navmesh/z_at_navmesh.nav.nav.ngc");
        var packed = await RunNav(pack, "--entry", "00000310.nav");
        Assert.Equal(packed, await RunNav(loose));
        using var ps2 = JsonDocument.Parse(packed);
        using var ngc = JsonDocument.Parse(await RunNav(bigEndian));
        Assert.Equal("little", ps2.RootElement.GetProperty("byteOrder").GetString());
        Assert.Equal("big", ngc.RootElement.GetProperty("byteOrder").GetString());
        foreach (var field in new[] { "positions", "triangles", "spatialIndex" })
        {
            Assert.True(JsonElement.DeepEquals(ps2.RootElement.GetProperty(field), ngc.RootElement.GetProperty(field)));
        }

        var positions = ps2.RootElement.GetProperty("positions");
        Assert.Equal(237, positions.GetArrayLength());
        Assert.Equal(-4299.625f, positions[0][0].GetSingle());
        Assert.Equal(390.625f, positions[0][1].GetSingle());
        Assert.Equal(-2282.25f, positions[0][2].GetSingle());
        var triangles = ps2.RootElement.GetProperty("triangles");
        Assert.Equal(250, triangles.GetArrayLength());
        var first = triangles[0];
        Assert.Equal(FirstTriangle, first.GetProperty("indices").EnumerateArray().Select(static e => e.GetInt32()));
        Assert.Equal(JsonValueKind.Null, first.GetProperty("neighbors")[0].ValueKind);
        Assert.Equal(1, first.GetProperty("neighbors")[1].GetInt32());
        Assert.Equal(3, first.GetProperty("neighbors")[2].GetInt32());
        var index = ps2.RootElement.GetProperty("spatialIndex");
        Assert.Equal(1216, index.GetProperty("triangleReferences").GetArrayLength());
        Assert.Equal(449, index.GetProperty("rangeOffsets").GetArrayLength());
    }

    [CorpusFact]
    public async Task StandaloneAndPackedMeshExportsPreserveRetailCoordinatesAndWinding()
    {
        var loose = RetailPath(ThawPs2, Ps2Zone + "/00000310.nav");
        var pak = RetailPath(ThawPs2, Ps2Zone + ".ps2");
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(loose),
            FileName = loose,
            OutputStem = "z_at",
            SourceKind = ModelSourceKind.Navigation,
            CancellationToken = token
        });
        var scene = NavigationMeshModel.CreateScene(document, new Uri(loose).AbsoluteUri, token);
        var native = Assert.Single(Assert.Single(scene.Meshes).Primitives);
        Assert.Equal(750, native.Indices.Count);
        Assert.Equal(FirstTriangle, native.Indices.Take(3));
        Assert.All(native.Vertices, vertex => Assert.InRange(Vector3.Distance(Vector3.UnitY, vertex.Normal), 0f, 0.000001f));

        const string prefix = "nmt-navigation-model-";
        var root = Directory.CreateTempSubdirectory(prefix);
        try
        {
            AssertBlendGeometry(document, native.Indices, Path.Combine(root.FullName, "z_at.blend"), token);
            await AssertExport([loose], Path.Combine(root.FullName, "loose"), token);
            await AssertExport([pak, "--entry", "00000310.nav"], Path.Combine(root.FullName, "packed"), token);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root.FullName, Path.GetTempPath(), prefix);
        }
    }

    private static void AssertBlendGeometry(ModelDocument document, IReadOnlyList<int> expectedIndices,
        string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, destination);
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);
        var primitive = manifest.RootElement.GetProperty("Meshes")[0].GetProperty("Primitives")[0];
        Assert.Equal(237, primitive.GetProperty("VertexCount").GetInt32());
        Assert.Equal(250, primitive.GetProperty("TriangleCount").GetInt32());
        using var indices = new BinaryReader(archive.GetEntry(primitive.GetProperty("IndexBuffer").GetString()!)!.Open());
        foreach (var expected in expectedIndices)
        {
            Assert.Equal(expected, indices.ReadInt32());
        }
        Assert.Equal(-1, indices.BaseStream.ReadByte());
    }

    private static async Task AssertExport(string[] input, string folder, CancellationToken token)
    {
        var command = Program.BuildRootCommand().Parse(["mesh", .. input, "--format", "glb", "-o", folder]);
        Assert.Empty(command.Errors);
        Assert.Equal(0, await command.InvokeAsync(new InvocationConfiguration(), token));
        var glb = ModelRoot.Load(Assert.Single(Directory.GetFiles(folder, "*.glb")));
        var primitive = Assert.Single(Assert.Single(glb.LogicalMeshes).Primitives);
        var positions = primitive.GetVertexAccessor("POSITION").AsVector3Array();
        Assert.All(positions, position => Assert.Equal(390.625f, position.Y));
        Assert.Equal(-7354f, positions.Min(position => position.X));
        Assert.Equal(-583.875f, positions.Max(position => position.X));
        Assert.Equal(-4100.3125f, positions.Min(position => position.Z));
        Assert.Equal(4771.1875f, positions.Max(position => position.Z));
        var faces = primitive.GetTriangleIndices().ToArray();
        Assert.Equal(250, faces.Length);
        Assert.All(faces, face =>
        {
            var a = positions[face.Item1];
            var b = positions[face.Item2];
            var c = positions[face.Item3];
            Assert.True(Vector3.Cross(b - a, c - a).Y > 0);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadsAnEmptyNavigationAsset(bool bigEndian)
    {
        var data = new byte[36];
        foreach (var offset in new[] { 0, 8, 12, 16, 24 })
        {
            data[offset + (bigEndian ? 3 : 0)] = 32;
        }

        var mesh = QbNavigationMesh.Read(data, TestContext.Current.CancellationToken);
        Assert.Equal(bigEndian, mesh.IsBigEndian);
        Assert.Empty(mesh.Positions);
        Assert.Empty(mesh.Triangles);
        Assert.Null(mesh.Spatial);
    }

    [Fact]
    public void ReadsOneTriangleAndRejectsAnIndexOutsideThePositionTable()
    {
        var data = new byte[154];
        uint[] words = [32, 3, 80, 96, 112, 1, 120, 0];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(i * 4), words[i]);
        }
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(32), -1);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(56), 1);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(64), 1);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(88), 1f / 3);
        foreach (var offset in new[] { 106, 108, 110 })
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(offset), 0xECFA);
        }
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(114), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(116), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(120), 1);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(124), -1);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(128), 1);
        BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(136), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(152), 1);

        var token = TestContext.Current.CancellationToken;
        var mesh = QbNavigationMesh.Read(data, token);
        Assert.Equal(3, mesh.Positions.Length);
        Assert.Equal((ushort)2, Assert.Single(mesh.Triangles).C);
        Assert.NotNull(mesh.Spatial);
        Assert.Equal((ushort)0, Assert.Single(mesh.Spatial.TriangleReferences));
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(116), 3);
        Assert.Throws<InvalidDataException>(() => QbNavigationMesh.Read(data, token));
    }

    private string RetailPath(string build, string member)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The original NAV corpus is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), member);
        Assert.SkipUnless(File.Exists(path), "The selected NAV asset is unavailable.");
        return path;
    }

    private static async Task<string> RunNav(string input, params string[] options)
    {
        var parsed = Program.BuildRootCommand().Parse(["qb", "nav", input, .. options]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        return output.ToString();
    }
}
