// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Models;
using NmtModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the picture of a PlayStation character in the pose its parts are stored in.</summary>
public sealed class PsxCharacterSceneAdapterTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>The scene keeps every part's stored position, its joint, its texture and no clip.</summary>
    [Theory]
    [InlineData("blackcat")]
    [InlineData("carnage")]
    // Holds lower levels of detail with textures of their own, which are not drawn.
    [InlineData("henchman")]
    public void KeepsTheStoredPoseAndPartsWithoutAClip(string stem)
    {
        var document = Parse(stem, out var path);
        var token = TestContext.Current.CancellationToken;
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, out var scene, out var reason, token), reason);

        var skeleton = Assert.Single(document.Skeletons);
        var skin = Assert.Single(scene.Skins);
        Assert.Equal(skeleton.Bones.Select(bone => bone.Name), skin.JointNodeIndices.Select(joint => scene.Nodes[joint].Name));
        Assert.Equal(skeleton.Bones.Select(bone => bone.InverseBindMatrix), skin.InverseBindMatrices);
        Assert.Empty(scene.Animations);
        var copy = Assert.Single(scene.Meshes);
        foreach (var (source, part) in Assert.Single(document.Meshes).Primitives.Zip(copy.Primitives))
        {
            Assert.Equal(source.MaterialIndex, part.MaterialIndex);
            Assert.Equal(source.Indices, part.Indices);
            Assert.Equal(source.Vertices.Select(vertex => vertex.Position), part.Vertices.Select(vertex => vertex.Position));
            Assert.NotNull(part.SkinInfluences);
            Assert.Equal(source.Skin!.Influences.Select(vertex => vertex.Joint0),
                part.SkinInfluences.JointIndices.Where((_, i) => i % part.SkinInfluences.InfluencesPerVertex == 0));
        }
        Assert.Equal(document.Textures.Count, scene.Images.Count);
        Assert.All(scene.Materials, material => Assert.False(material.Unlit));
        Assert.All(scene.Samplers, sampler => Assert.Equal(SceneTextureFilter.Nearest, sampler.MagFilter));

        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(pose, token);
        Assert.NotNull(ScenePoseBounds.Measure(pose, token));
    }

    /// <summary>A part that blends by another equation than the half average is refused with that reason.</summary>
    [Fact]
    public void AnotherBlendEquationIsRefused()
    {
        var document = Parse("chopper", out var path);
        Assert.False(PsxCharacterSceneAdapter.TryAdaptRest(document, path, out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains("half-background", reason, StringComparison.Ordinal);
    }

    /// <summary>A file that is not a character with a hierarchy is refused before any copying.</summary>
    [Fact]
    public void AStaticModelIsNotACharacter()
    {
        var document = Parse("goldfish", out var path);
        Assert.False(PsxCharacterSceneAdapter.TryAdaptRest(document, path, out _, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Contains("one hierarchy of parts", reason, StringComparison.Ordinal);
    }

    private NmtModelDocument Parse(string stem, out string path)
    {
        var found = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(found is null, "The original Spider-Man PlayStation disc files are unavailable.");
        path = found!;
        var source = new FileSystemAssetSource(path);
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = stem, SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }
}
