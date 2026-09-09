using NeversoftMultitool.Tests.Helpers;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.N64;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class MeshCommandN64CollisionOverlayTests(TestPaths paths)
{
    private const string Thps1N64Build =
        "Tony Hawk's Pro Skater (2000-2-29, N64 - Final)";

    private const string Thps1N64Rom = "Tony Hawk's Pro Skater (USA).z64";

    [CorpusFact]
    public void CollisionOverlayFlag_AddsTheInlineN64SurfaceAndDefaultOmitsIt()
    {
        var romPath = paths.FindSampleFile(Thps1N64Build, Thps1N64Rom);
        Assert.SkipWhen(romPath == null, "THPS1 N64 ROM sample not available");

        var backend = ArchiveAssetBackend.TryOpen(romPath);
        Assert.NotNull(backend);
        using var fileSystem = backend.FileSystem;
        var entry = N64Bundles.FindBundle(backend, "004");
        var source = new ArchiveAssetSource(backend, entry);

        using var temp = new TempDirectory();
        var bundleDirectory = Path.Combine(temp.Path, "models", "004");
        var group2Directory = Path.Combine(temp.Path, "group2");
        Directory.CreateDirectory(bundleDirectory);
        Directory.CreateDirectory(group2Directory);

        var shellPath = Path.Combine(bundleDirectory, entry.Name);
        File.WriteAllBytes(shellPath, source.ReadBytes());
        File.WriteAllBytes(
            Path.Combine(bundleDirectory, "renderbank-id.bin"),
            Assert.IsType<byte[]>(source.TryReadCompanion("renderbank-id.bin")));
        File.WriteAllBytes(
            Path.Combine(bundleDirectory, "bounds.bin"),
            Assert.IsType<byte[]>(source.TryReadCompanion("bounds.bin")));
        var renderBankId = Assert.IsType<uint>(
            N64ModelCompanions.TryReadRenderBankId(source));
        File.WriteAllBytes(
            Path.Combine(group2Directory, $"{renderBankId:D3}.bin"),
            Assert.IsType<byte[]>(N64ModelCompanions.TryReadRenderBank(source)));

        var plainDirectory = Path.Combine(temp.Path, "plain");
        Assert.Equal(0, MeshCommand.Create()
            .Parse([shellPath, "--output", plainDirectory])
            .Invoke());
        var overlayDirectory = Path.Combine(temp.Path, "overlay");
        Assert.Equal(0, MeshCommand.Create()
            .Parse([shellPath, "--output", overlayDirectory, "--collision-overlay"])
            .Invoke());

        var plain = ReadOnlyGlb(plainDirectory);
        var overlay = ReadOnlyGlb(overlayDirectory);
        Assert.DoesNotContain(plain.LogicalMaterials,
            static material => material.Name == "n64_collision_trigger_overlay");
        Assert.Contains(overlay.LogicalMaterials,
            static material => material.Name == "n64_collision_trigger_overlay");
        Assert.True(TriangleCount(overlay) > TriangleCount(plain));
    }

    private static int TriangleCount(ModelRoot model)
    {
        return model.LogicalMeshes
            .SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.GetTriangleIndices().Count());
    }

    private static ModelRoot ReadOnlyGlb(string outputDirectory)
    {
        var path = Assert.Single(Directory.GetFiles(
            outputDirectory, "*.glb", SearchOption.AllDirectories));
        using var stream = File.OpenRead(path);
        return ModelRoot.ReadGLB(stream);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "nmt-n64-collision-cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}