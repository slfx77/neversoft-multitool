// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     A PS1 level's background reaches the native scene as the engine draws it: the framebuffer clear as the scene's
///     backdrop, each registered sky layer as a sky node at the eye in paint order, and an unregistered backdrop left out
///     by name (level track L6).
/// </summary>
public sealed class PsxSceneSkyTests(TestPaths paths)
{
    private const string Thps1 = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>Downhill Jam's two layers paint by registration rank, at the eye, over the level's clear.</summary>
    [CorpusFact]
    public void Downhill_DrawsItsSkyLayersByRankOverTheClear()
    {
        var (path, level) = Parse(Thps1, "skdown.psx");
        var token = TestContext.Current.CancellationToken;
        var layers = level.Nodes
            .Select(node => node.MeshIndex is { } mesh ? Layer(level.Meshes[mesh]) : null)
            .OfType<PsxSkyRenderMetadata>()
            .ToArray();
        Assert.Equal(2, layers.Length);
        Assert.Equal(layers.Select(static layer => layer.LayerIndex).Order(), layers.Select(static layer => layer.LayerIndex));

        var subset = PsxNativeSceneSubset.Create(level, token);
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(subset.Document, path, out var scene,
            out var reason, token), reason);

        Assert.NotNull(PsxSceneSky.Backdrop(scene!));
        var sky = PsxSceneSky.SkyNodes(scene!);
        Assert.Equal(2, sky.Count(static flag => flag));
        for (var index = 0; index < sky.Length; index++)
        {
            if (sky[index])
            {
                Assert.True(PsxSceneSky.IsSkyNode(scene!.Nodes[index]));
                Assert.Equal(Vector3.Zero, scene.Nodes[index].LocalTransform.Translation);
            }
        }
        AssertSkyIsUnordered(scene!);
    }

    /// <summary>
    ///     Spider-Man's three-layer levels are admitted; every unregistered backdrop is a mesh-less placeholder named in
    ///     the not-drawn list, a level whose start node is not proven says so, and a sky layer's semi-transparent
    ///     surfaces (l2a1, l8a2) blend in the sky's own order, without the world's farthest-first order Shared refuses
    ///     on a sky node.
    /// </summary>
    /// <param name="file">The level file.</param>
    /// <param name="stillFrame">Whether the level is adapted for one picture rather than the view.</param>
    [CorpusTheory]
    [InlineData("l1a1_g.psx", false)]
    [InlineData("l1a2_g.psx", false)]
    [InlineData("l2a1_g.psx", true)] // Its sprite corners pulse, which only a still picture holds.
    [InlineData("l8a2_g.psx", false)]
    public void SpiderManLevels_LeaveOutOnlyTheUnregisteredBackdrops(string file, bool stillFrame)
    {
        var (path, level) = Parse(SpiderMan, file);
        var token = TestContext.Current.CancellationToken;

        var subset = PsxNativeSceneSubset.Create(level, token);

        var unregistered = Enumerable.Range(0, level.Nodes.Count)
            .Where(index => level.Nodes[index].MeshIndex is { } mesh && Layer(level.Meshes[mesh]) is { Unregistered: true })
            .ToArray();
        foreach (var index in unregistered)
        {
            Assert.Null(subset.Document.Nodes[index].MeshIndex);
        }
        Assert.Equal(level.Nodes.Count, subset.Document.Nodes.Count);
        Assert.Equal(unregistered.Length, subset.NotDrawn.Count(static line => line.Contains("distant backdrop", StringComparison.Ordinal)));
        var doubt = level.Meshes.Any(static mesh => Layer(mesh) is { StartNodeNotProven: true });
        Assert.Equal(doubt, subset.NotDrawn.Any(static line => line.StartsWith("Sky layers:", StringComparison.Ordinal)));
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(subset.Document, path, out var scene,
            out var reason, token, stillFrame), reason);
        Assert.NotNull(PsxSceneSky.Backdrop(scene!));
        AssertSkyIsUnordered(scene!);
    }

    /// <summary>No sky node draws a surface with an authored order, which Shared refuses outside the world pass.</summary>
    /// <param name="scene">The admitted packet scene.</param>
    private static void AssertSkyIsUnordered(SharedModelDocument scene)
    {
        var sky = PsxSceneSky.SkyNodes(scene);
        for (var index = 0; index < sky.Length; index++)
        {
            if (sky[index] && scene.Nodes[index].MeshIndex is { } mesh)
            {
                Assert.All(scene.Meshes[mesh].Primitives, primitive =>
                    Assert.Null(scene.Materials[primitive.MaterialIndex!.Value].RenderState?.DrawOrder));
            }
        }
    }

    private (string Path, ModelDocument Level) Parse(string build, string file)
    {
        var path = paths.FindSampleFile(build, file);
        Assert.SkipWhen(path == null, file + " is not available");
        var level = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = file,
            OutputStem = Path.GetFileNameWithoutExtension(file),
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = true
        });
        return (path, level);
    }

    private static PsxSkyRenderMetadata? Layer(ModelMesh mesh) =>
        mesh.Primitives.SelectMany(static primitive => primitive.NativeMetadata).OfType<PsxSkyRenderMetadata>()
            .FirstOrDefault();
}
