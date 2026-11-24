// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GbaLaterLevelSceneAdapterTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData(3, 9, 21550, false)]
    [InlineData(4, 8, 54215, true)]
    public void OriginalMapUsesStoredArtworkPixelsAndSelectedRails(int game, int levelCount,
        int surfaceTriangles, bool conditionalOnly)
    {
        var path = paths.FindRetailThpsGbaRom(game);
        Assert.SkipWhen(path is null, $"THPS{game} GBA cartridge unavailable.");
        var archive = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(path));
        using var lifetime = archive.FileSystem;
        var levels = archive.Entries.Where(e => e.Name.EndsWith(GbaLevelCarver.LevelSuffix, StringComparison.Ordinal)).ToArray();
        Assert.Equal(levelCount, levels.Length);
        var entry = Assert.Single(levels, e => e.Name == "0_level.lvl.gba");
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            SourceKind = ModelSourceKind.GbaLevel, Source = new ArchiveAssetSource(archive, entry),
            FileName = entry.Name, OutputStem = entry.Name, CancellationToken = token,
            VisibilityOverrides = conditionalOnly ? new Dictionary<string, bool>
            {
                [GbaLaterRailGeometryWriter.GroupId] = false,
                [GbaLaterRailGeometryWriter.ConditionalGroupId] = true
            } : null
        });
        var level = Assert.IsType<GbaLevelNativeSource>(document.NativeSource);
        Assert.True(level.StoredArtOrigin.HasValue);
        var origin = level.StoredArtOrigin.Value;
        Assert.True(GbaLevelSceneAdapter.TryAdapt(document, entry.FullName, out var scene, out var reason, token), reason);
        var surface = Assert.Single(scene.Meshes, m => m.Name == level.LevelName);
        Assert.Equal(surfaceTriangles, surface.Primitives.Sum(p => p.Indices.Count / 3));

        var image = Assert.Single(scene.Images);
        var info = Image.Identify(image.LegacyContent);
        const float scale = GbaLevelGeometryWriter.Scale;
        foreach (var primitive in surface.Primitives)
        {
            Assert.NotNull(scene.Materials[primitive.MaterialIndex!.Value].Texture);
            var sample = primitive.Vertices[primitive.Vertices.Count / 2];
            var position = sample.Position / scale;
            var (x, y) = GbaLevelArtProjection.Project(origin, position.Z, position.X, position.Y);
            Assert.InRange(Math.Abs(x - sample.TexCoord.X * info.Width), 0, 0.01);
            Assert.InRange(Math.Abs(y - sample.TexCoord.Y * info.Height), 0, 0.01);
        }
        var main = GbaRailGeometryWriter.MeshPrefix + "grind";
        var conditional = GbaRailGeometryWriter.MeshPrefix + "conditional";
        Assert.Contains(document.Meshes, m => m.Name == main);
        foreach (var mesh in document.Meshes.Where(m => m.Name == main || m.Name == conditional))
        {
            var enabled = mesh.Name == (conditionalOnly ? conditional : main);
            Assert.Equal(enabled, scene.Meshes.Any(m => m.Name == mesh.Name));
            Assert.All(mesh.Primitives, p => Assert.Null(document.Materials[p.MaterialIndex].TextureIndex));
        }
    }
}
