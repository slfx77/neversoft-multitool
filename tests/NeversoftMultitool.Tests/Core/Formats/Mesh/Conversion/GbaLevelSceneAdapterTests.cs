// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class GbaLevelSceneAdapterTests(TestPaths paths)
{
    [CorpusFact]
    public void NineRetailMapsRetainTheirArtworkSurfaceAndDefaultRails()
    {
        var archive = OpenRetailCartridge();
        using var lifetime = archive.FileSystem;
        var entries = archive.Entries.Where(e => e.Name.EndsWith(GbaLevelCarver.LevelSuffix, StringComparison.Ordinal)).ToArray();
        Assert.Equal(9, entries.Length);
        var token = TestContext.Current.CancellationToken;
        foreach (var entry in entries)
        {
            var source = new ArchiveAssetSource(archive, entry);
            var document = Parse(source);
            Assert.True(GbaLevelSceneAdapter.TryAdapt(document, entry.FullName, out var scene, out var reason, token), reason);
            var image = Assert.Single(scene.Images);
            Assert.Equal(Assert.Single(document.Textures).PngBytes, image.CopyContent());
            var sampler = Assert.Single(scene.Samplers);
            Assert.Equal(SceneTextureWrap.ClampToEdge, sampler.WrapU);
            Assert.Equal(SceneTextureWrap.ClampToEdge, sampler.WrapV);

            var sourceMeshes = document.Meshes.Where(m => !m.Name.StartsWith(GbaLevelEntityMarkers.MeshPrefix,
                StringComparison.Ordinal)).ToArray();
            Assert.Equal(sourceMeshes.Select(m => m.Name), ActiveMeshNames(document));
            Assert.Equal(sourceMeshes.Select(m => m.Name), scene.Meshes.Select(m => m.Name));
            Assert.Equal(scene.Meshes.Count, Assert.Single(scene.Scenes).RootNodeIndices.Count);
            foreach (var (original, visible) in sourceMeshes.Zip(scene.Meshes))
            {
                Assert.Equal(original.Primitives.Count, visible.Primitives.Count);
                foreach (var (stored, rendered) in original.Primitives.Zip(visible.Primitives))
                {
                    var material = scene.Materials[rendered.MaterialIndex!.Value];
                    Assert.True(material.Unlit);
                    Assert.Equal(SceneAlphaMode.Opaque, material.AlphaMode);
                    Assert.Equal(!original.Name.StartsWith(GbaRailGeometryWriter.MeshPrefix, StringComparison.Ordinal),
                        material.Texture.HasValue);
                    Assert.True(stored.Indices.SequenceEqual(rendered.Indices));
                    Assert.Equal(stored.Vertices.Length, rendered.Vertices.Count);
                    foreach (var corner in new[] { 0, stored.Vertices.Length / 2, stored.Vertices.Length - 1 })
                    {
                        var a = stored.Vertices[corner];
                        var b = rendered.Vertices[corner];
                        Assert.Equal((a.Position, a.Normal, a.Color, a.TexCoord), (b.Position, b.Normal, b.Color, b.TexCoord));
                    }
                }
            }
            if (entry.Name == "0_hangar.lvl.gba")
            {
                Assert.Equal(14739, scene.Meshes[0].Primitives.Sum(p => p.Indices.Count / 3));
                Assert.Contains(scene.Meshes, m => m.Name == "rails__grind");
            }
        }
    }

    [CorpusFact]
    public void HangarSwitchesRailsMarkersAndBoundaryInNativeGeometry()
    {
        var archive = OpenRetailCartridge();
        using var lifetime = archive.FileSystem;
        var hangar = Assert.Single(archive.Entries, e => e.Name == "0_hangar.lvl.gba");
        var document = Parse(new ArchiveAssetSource(archive, hangar), new Dictionary<string, bool>
        {
            [GbaRailGeometryWriter.GroupId] = false,
            [GbaLevelEntityMarkers.GroupId] = true,
            [GbaLevelGeometryWriter.BoundaryGroupId] = true
        });
        Assert.True(GbaLevelSceneAdapter.TryAdapt(document, hangar.FullName, out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        var surface = Assert.Single(scene.Meshes, m => m.Name == "Hangar");
        Assert.True(surface.Primitives.Sum(p => p.Indices.Count / 3) > 14739);
        Assert.Contains(document.Meshes, m => m.Name == "rails__grind");
        Assert.Equal(ActiveMeshNames(document), scene.Meshes.Select(m => m.Name));
        Assert.DoesNotContain(scene.Meshes, m => m.Name.StartsWith(GbaRailGeometryWriter.MeshPrefix, StringComparison.Ordinal));
        var markers = scene.Meshes.Where(m => m.Name.StartsWith(GbaLevelEntityMarkers.MeshPrefix, StringComparison.Ordinal))
            .SelectMany(m => m.Primitives).ToArray();
        Assert.Equal(62 * 8, markers.Sum(p => p.Indices.Count / 3));
        Assert.All(markers, p => Assert.Null(scene.Materials[p.MaterialIndex!.Value].Texture));

        // Levels' single and checked-row compatibility captures encode this same active scene.
        var (bytes, _) = ModelExportService.BuildGlbBytes(document);
        Assert.NotNull(bytes);
        var encoded = SharpGLTF.Schema2.ModelRoot.ParseGLB(bytes);
        Assert.Equal(ActiveMeshNames(document).Order(), encoded.LogicalMeshes.Select(m => m.Name).Order());
    }

    private static IEnumerable<string> ActiveMeshNames(ModelDocument document) =>
        Assert.Single(document.Scenes).RootNodeIndices.Select(index => document.Nodes[index].Name);

    private ArchiveAssetBackend OpenRetailCartridge()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (2001-6-11, GBA - Final)",
            "Tony Hawk's Pro Skater 2 (USA, Europe).gba");
        Assert.SkipWhen(path is null, "The original THPS2 GBA cartridge is unavailable.");
        return Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(path));
    }

    private static ModelDocument Parse(AssetSource source, IReadOnlyDictionary<string, bool>? overrides = null) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = source.EntryName, SourceKind = ModelSourceKind.GbaLevel,
            VisibilityOverrides = overrides, CancellationToken = TestContext.Current.CancellationToken
        });
}
