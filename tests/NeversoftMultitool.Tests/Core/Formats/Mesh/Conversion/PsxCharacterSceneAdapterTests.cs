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
    private const string SpiderMan2 = "Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)";

    /// <summary>The scene keeps every part's stored position, its joint, its texture and no clip.</summary>
    [Theory]
    [InlineData("blackcat")]
    [InlineData("carnage")]
    // Holds lower levels of detail with textures of their own, which are not drawn.
    [InlineData("henchman")]
    public void KeepsTheStoredPoseAndPartsWithoutAClip(string stem)
    {
        var document = Parse(SpiderMan, stem, out var path);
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

    /// <summary>A part that adds or subtracts its face is refused, naming each equation the stock scene cannot draw.</summary>
    /// <remarks>
    ///     chopper also holds rate-0 textures with solid and STP texels and untextured rate-0 faces, which are drawn;
    ///     torch and fire also hold texture wibbles, which do not decide the reason.
    /// </remarks>
    [Theory]
    [InlineData("chopper", new[] { 1 })]
    [InlineData("torch", new[] { 1 })]
    [InlineData("fire", new[] { 1, 2 })]
    public void AddingOrSubtractingTheFaceIsRefusedByEquation(string stem, int[] rates)
    {
        var document = Parse(SpiderMan, stem, out var path);
        Assert.False(PsxCharacterSceneAdapter.TryAdaptRest(document, path, out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.NotNull(reason);
        for (var rate = 1; rate <= 3; rate++)
        {
            if (rates.Contains(rate))
            {
                Assert.Contains($"ABR {rate} (", reason, StringComparison.Ordinal);
            }
            else
            {
                Assert.DoesNotContain($"ABR {rate}", reason, StringComparison.Ordinal);
            }
        }
        Assert.DoesNotContain("wibble", reason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     A wibbled part at rest shows its clock-zero texels. Every amplitude in these records is below the game's gate
    ///     of 6, read from the disc's executable, so the loader zeroes the wave whatever the file stores, and the texels
    ///     are the stored ones. A clip runs the clock and is refused.
    /// </summary>
    [Theory]
    [InlineData("shocker")]
    [InlineData("electro")]
    public void ATextureWibbleAtRestShowsItsClockZeroTexels(string stem)
    {
        var document = Parse(SpiderMan2, stem, out var path);
        var token = TestContext.Current.CancellationToken;
        var source = Assert.Single(document.Meshes);
        // The writer applies the loader's zero flags, so the corners keep their record with amplitude 0.
        Assert.Contains(source.Primitives, part => part.Vertices.Any(vertex => vertex.TextureWibble is { UAmplitude: 0 }));
        var parsedSource = Assert.IsType<PsxNativeSource>(document.NativeSource);
        var gate = parsedSource.EngineProfile.WibbleSineGate;
        Assert.Equal(6, gate);
        Assert.Contains(parsedSource.File.Meshes.SelectMany(mesh => mesh.Faces), face =>
            face.TextureWibble is { } wibble && wibble.ZeroAmplitudes(gate).ZeroU &&
            wibble.Vertices.Any(corner => corner.UAmplitudePhase >> 4 is > 0 and < 6));

        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, out var scene, out var reason, token), reason);
        foreach (var (part, copy) in source.Primitives.Zip(Assert.Single(scene.Meshes).Primitives))
        {
            Assert.Equal(part.Vertices.Select(vertex => vertex.TexCoord), copy.Vertices.Select(vertex => vertex.TexCoord));
        }

        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.False(PsxCharacterSceneAdapter.TryBuild(document, native, path, withClips: true, out _, out reason, token));
        Assert.Contains("texture wibble", reason, StringComparison.Ordinal);
    }

    /// <summary>A file that is not a character with a hierarchy is refused before any copying.</summary>
    [Fact]
    public void AStaticModelIsNotACharacter()
    {
        var document = Parse(SpiderMan, "goldfish", out var path);
        Assert.False(PsxCharacterSceneAdapter.TryAdaptRest(document, path, out _, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Contains("one hierarchy of parts", reason, StringComparison.Ordinal);
    }

    private NmtModelDocument Parse(string build, string stem, out string path)
    {
        var found = paths.FindSampleFile(build, $"{stem}.psx");
        Assert.SkipWhen(found is null, $"The original {build} disc files are unavailable.");
        path = found!;
        var source = new FileSystemAssetSource(path);
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = stem, SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }
}
