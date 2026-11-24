using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspRemixLevelObjectTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string Sign = "LO_forlease03";
    private const string Gate = "LO_YardGates02";

    [CorpusFact]
    public void TrainingObjectsAreEditableAndExportWithTheirOwnGeometryAndTextures()
    {
        var path = paths.FindSampleFile(Build, "tr.psp_level");
        Assert.SkipWhen(path is null, "Remix Training scene unavailable.");
        var source = new FileSystemAssetSource(path);
        var included = Parse(source, true);
        var excluded = Parse(source, false);
        Assert.Single(included.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        Assert.Single(excluded.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        Assert.Contains(excluded.Meshes, mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal));
        Assert.Contains(excluded.Meshes, mesh => mesh.Name.StartsWith("level__", StringComparison.Ordinal));
        Assert.DoesNotContain(excluded.Nodes, node => IsTarget(node.Name));
        Assert.DoesNotContain(excluded.Meshes, mesh => IsTarget(mesh.Name));

        var (glb, _) = ModelExportService.BuildGlbBytes(included);
        Assert.NotNull(glb);
        using var stream = new MemoryStream(glb, writable: false);
        var exported = ModelRoot.ReadGLB(stream);
        VerifyObject(included, Sign, true, exported);
        VerifyObject(included, Gate, true, exported);
        Assert.True(included.TriangleCount > excluded.TriangleCount);
    }

    [CorpusFact]
    public void TrainingInItsOriginalDatapWadResolvesTheCompanionFromTheSameLevelDirectory()
    {
        var path = paths.FindSampleFile(Build, "datap.wad");
        Assert.SkipWhen(path is null, "Remix datap.wad unavailable.");
        var backend = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(backend);
        using var owner = backend.FileSystem;
        var entries = backend.Entries.Where(entry => string.Equals(
            entry.FullName.Replace('\\', '/').TrimStart('/'), "levels/tr/tr.psp_level",
            StringComparison.OrdinalIgnoreCase)).ToArray();
        // The original WAD stores this scene twice, once alongside its geometry and textures.
        Assert.Equal(2, entries.Length);
        var excluded = Parse(new ArchiveAssetSource(backend, entries[0]), false);
        Assert.DoesNotContain(excluded.Nodes, node => IsTarget(node.Name));
        foreach (var entry in entries)
        {
            var source = new ArchiveAssetSource(backend, entry);
            Assert.Null(source.FileSystemPath);
            var included = Parse(source, true);
            VerifyObject(included, Sign, false);
            VerifyObject(included, Gate, false);
            Assert.True(included.TriangleCount > excluded.TriangleCount);
        }
    }

    private static ModelDocument Parse(AssetSource source, bool include) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "tr",
            SourceKind = ModelSourceKind.XbxScene,
            IncludeLevelObjects = include,
            CancellationToken = TestContext.Current.CancellationToken
        });

    private static bool IsTarget(string name) =>
        name.EndsWith(Sign, StringComparison.Ordinal) || name.EndsWith(Gate, StringComparison.Ordinal);

    private static void VerifyObject(ModelDocument document, string name, bool composed, ModelRoot? glb = null)
    {
        var node = Assert.Single(document.Nodes, node => node.Name.EndsWith(name, StringComparison.Ordinal));
        if (composed) Assert.StartsWith("level__", node.Name, StringComparison.Ordinal);
        Assert.True(node.MeshIndex.HasValue);
        var mesh = document.Meshes[node.MeshIndex.Value];
        Assert.EndsWith(name, mesh.Name, StringComparison.Ordinal);
        var tris = mesh.Primitives.Sum(primitive => primitive.TriangleCount);
        var expected = name == Sign
            ? new Dictionary<uint, int> { [0xF600020F] = 7 }
            : new Dictionary<uint, int>
            {
                [0xF60000BC] = 8, [0xF60000E6] = 8, [0xF60000F6] = 8,
                [0xF6000131] = 8, [0xF60001E2] = 9
            };
        Assert.Equal(expected.Values.Sum(), tris);
        var byTexture = new Dictionary<uint, int>();
        foreach (var primitive in mesh.Primitives)
        {
            var material = document.Materials[primitive.MaterialIndex];
            Assert.True(material.TextureIndex.HasValue);
            var texture = document.Textures[material.TextureIndex.Value];
            Assert.True(texture.NativeChecksum.HasValue);
            Assert.NotEmpty(texture.PngBytes!);
            var id = texture.NativeChecksum.Value;
            byTexture[id] = byTexture.GetValueOrDefault(id) + primitive.TriangleCount;
        }
        Assert.Equal(expected.OrderBy(pair => pair.Key), byTexture.OrderBy(pair => pair.Key));
        AssertPlacement(name, node.Transform);

        if (glb is null) return;
        var instance = Assert.Single(glb.LogicalNodes, candidate => candidate.Mesh?.Name == mesh.Name);
        AssertPlacement(name, instance.WorldMatrix);
        Assert.Equal(tris, instance.Mesh.Primitives.Sum(p => p.GetTriangleIndices().Count()));
        Assert.All(instance.Mesh.Primitives, primitive =>
        {
            Assert.NotNull(primitive.GetVertexAccessor("TEXCOORD_0"));
            Assert.NotNull(primitive.Material?.FindChannel("BaseColor")?.Texture?.PrimaryImage);
        });
    }

    private static void AssertPlacement(string name, Matrix4x4 actual)
    {
        var position = name == Sign
            ? new Vector3(7591.512f, -108.21894f, 615.6497f)
            : new Vector3(5021.509f, .932243f, 1312.3726f);
        var rotation = name == Sign ? Matrix4x4.CreateRotationY(.785398f) : Matrix4x4.Identity;
        Assert.InRange(Vector3.Distance(actual.Translation, position), 0f, .001f);
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
            Assert.InRange(Vector3.Distance(Vector3.TransformNormal(axis, actual),
                Vector3.TransformNormal(axis, rotation)), 0f, .00001f);
    }
}
