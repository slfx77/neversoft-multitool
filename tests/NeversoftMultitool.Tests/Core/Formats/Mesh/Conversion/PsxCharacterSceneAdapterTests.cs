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
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);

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
        Assert.All(scene.Samplers, sampler => Assert.Equal(SceneTextureFilter.Nearest, sampler.MagFilter));

        var evaluator = ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        evaluator.EvaluateRest(pose, token);
        Assert.NotNull(ScenePoseBounds.Measure(pose, token));
    }

    /// <summary>
    ///     The final's character viewer lights a figure only when one of its faces is lit. These figures have such faces,
    ///     so they keep their light.
    /// </summary>
    [Theory]
    [InlineData("blackcat")]
    [InlineData("carnage")]
    public void AFigureWithALitFaceKeepsItsLight(string stem)
    {
        var document = Parse(SpiderMan, stem, out var path);
        var token = TestContext.Current.CancellationToken;
        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.True(native.SpiderManShell is { ViewerLightsOnlyFiguresWithALitFace: true },
            "The final's shell.bin carries the viewer's lit-face rule.");
        Assert.True(PsxCharacterSceneAdapter.HasALitFace(native.File));
        Assert.False(PsxCharacterSceneAdapter.DrawsUnlit(native, Path.GetFileName(path)));

        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        Assert.All(scene.Materials, material => Assert.False(material.Unlit));
    }

    /// <summary>
    ///     A figure without a lit face, lower levels of detail included, is drawn at its stored colours, as the final's
    ///     viewer draws it: without the item light and flags 0x480, ProcessPolys draws each of its faces unlit.
    /// </summary>
    [Theory]
    // henchman, henchngt, thug and lizman also hold lower levels of detail, which the walk reads too.
    [InlineData("henchman")]
    [InlineData("henchngt")]
    [InlineData("thug")]
    [InlineData("police")]
    [InlineData("swat")]
    [InlineData("lizman")]
    public void AFigureWithoutALitFaceIsDrawnUnlit(string stem)
    {
        var document = Parse(SpiderMan, stem, out var path);
        var token = TestContext.Current.CancellationToken;
        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.True(native.SpiderManShell is { ViewerLightsOnlyFiguresWithALitFace: true },
            "The final's shell.bin carries the viewer's lit-face rule.");
        Assert.False(PsxCharacterSceneAdapter.HasALitFace(native.File));
        Assert.True(PsxCharacterSceneAdapter.DrawsUnlit(native, Path.GetFileName(path)));

        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        Assert.NotEmpty(scene.Materials);
        Assert.All(scene.Materials, material => Assert.True(material.Unlit));
    }

    /// <summary>
    ///     The file alone cannot prove that a figure is drawn unlit, so without the shell's rule the same figure keeps its
    ///     light; so does the skater route, which builds through <see cref="PsxCharacterSceneAdapter.TryBuild" />.
    /// </summary>
    [Fact]
    public void AFigureKeepsItsLightWhereTheBuildDoesNotProveTheRule()
    {
        var parsed = Parse(SpiderMan, "henchman", out var path);
        var token = TestContext.Current.CancellationToken;
        var document = WithoutTheShell(parsed);
        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.Null(native.SpiderManShell);
        Assert.False(PsxCharacterSceneAdapter.HasALitFace(native.File));
        Assert.False(PsxCharacterSceneAdapter.DrawsUnlit(native, Path.GetFileName(path)));

        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        Assert.All(scene.Materials, material => Assert.False(material.Unlit));

        var withShell = Assert.IsType<PsxNativeSource>(parsed.NativeSource);
        Assert.True(PsxCharacterSceneAdapter.DrawsUnlit(withShell, Path.GetFileName(path)));
        Assert.True(PsxCharacterSceneAdapter.TryBuild(parsed, withShell, path, withClips: false, out var built, out reason,
            token), reason);
        Assert.All(built.Materials, material => Assert.False(material.Unlit));
    }

    /// <summary>
    ///     Enter Electro's viewer lights the mercenary whatever its faces: after the lit-face walk its type switch sets
    ///     flags 0x480 for type 334 with no test (final: shell.bin 0x372C-0x374C). mercthug has no lit face and keeps
    ///     its light; the build's other figures without a lit face are drawn unlit.
    /// </summary>
    /// <param name="stem">The model file's name without extension.</param>
    /// <param name="unlit">Whether the figure is drawn without light.</param>
    [Theory]
    [InlineData("mercthug", false)]
    [InlineData("hostage", true)]
    [InlineData("thug", true)]
    [InlineData("lizman", true)]
    public void EnterElectroLightsTheMercenaryWhateverItsFaces(string stem, bool unlit)
    {
        var document = Parse(SpiderMan2, stem, out var path);
        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        var shell = native.SpiderManShell;
        Assert.NotNull(shell);
        Assert.True(shell.ViewerLightsOnlyFiguresWithALitFace, "Enter Electro's shell.bin carries the viewer's lit-face rule.");
        Assert.Equal(new[] { 334 }, shell.ViewerAlwaysLitTypes);
        Assert.False(PsxCharacterSceneAdapter.HasALitFace(native.File));

        Assert.Equal(unlit, PsxCharacterSceneAdapter.DrawsUnlit(native, Path.GetFileName(path)));
    }

    /// <summary>
    ///     A part that adds or takes away its face draws by its equation: rate 1 adds the face at weight 1, rate 2 takes
    ///     it away at weight 1, and each such material is drawn with display-domain blending.
    /// </summary>
    /// <remarks>
    ///     Besides the key, the textures of these faces hold only STP texels (chopper's slot 18, torch's slot 5, fire's
    ///     slots 0 and 1, each 64 by 64 texels), so each draws in one blended pass. chopper also holds rate-0 textures
    ///     with solid and STP texels and untextured rate-0 faces; torch and fire also hold texture wibbles, which show
    ///     their clock-zero texels at rest.
    /// </remarks>
    [Theory]
    [InlineData("chopper", new[] { 1 })]
    [InlineData("torch", new[] { 1 })]
    [InlineData("fire", new[] { 1, 2 })]
    public void AddingOrSubtractingTheFaceIsDrawnByItsEquation(string stem, int[] rates)
    {
        var document = Parse(SpiderMan, stem, out var path);
        var token = TestContext.Current.CancellationToken;
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);

        var drawn = scene.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Select(static primitive => primitive.MaterialIndex).OfType<int>().ToHashSet();
        var displayBlends = PsxCharacterSceneAdapter.DisplayBlendMaterials(scene);
        for (var rate = 1; rate <= 3; rate++)
        {
            var mode = rate == 2 ? SceneAlphaMode.Subtractive : SceneAlphaMode.Additive;
            var weight = rate == 3 ? .25f : 1f;
            var equation = drawn.Where(i => scene.Materials[i].AlphaMode == mode && scene.Materials[i].BaseColor.W == weight)
                .ToArray();
            if (rates.Contains(rate))
            {
                Assert.Contains(document.Materials, material => material.PsxBlend?.Rate == rate);
                Assert.NotEmpty(equation);
                Assert.All(equation, material => Assert.Contains(material, displayBlends));
            }
            else
            {
                Assert.Empty(equation);
            }
        }
        Assert.All(drawn.Where(i => scene.Materials[i].AlphaMode is SceneAlphaMode.Blend or SceneAlphaMode.Additive or
            SceneAlphaMode.Subtractive), material => Assert.Contains(material, displayBlends));
    }

    /// <summary>
    ///     A wibbled part at rest shows its clock-zero texels. Every amplitude in these records is below the game's gate
    ///     of 6, read from the disc's executable, so the loader zeroes the wave whatever the file stores, and the texels
    ///     are the stored ones. No build passes a character's region to the wibble routine (the survey of all sixteen
    ///     executables), so a playing clip draws the stored texels as well.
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

        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out var scene, out var reason, token), reason);
        foreach (var (part, copy) in source.Primitives.Zip(Assert.Single(scene.Meshes).Primitives))
        {
            Assert.Equal(part.Vertices.Select(vertex => vertex.TexCoord), copy.Vertices.Select(vertex => vertex.TexCoord));
        }

        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.True(PsxCharacterSceneAdapter.TryBuild(document, native, path, withClips: true, out var playing,
            out reason, token), reason);
        foreach (var (part, copy) in source.Primitives.Zip(Assert.Single(playing.Meshes).Primitives))
        {
            Assert.Equal(part.Vertices.Select(vertex => vertex.TexCoord), copy.Vertices.Select(vertex => vertex.TexCoord));
        }
    }

    /// <summary>A file that is not a character with a hierarchy is refused before any copying.</summary>
    [Fact]
    public void AStaticModelIsNotACharacter()
    {
        var document = Parse(SpiderMan, "goldfish", out var path);
        Assert.False(PsxCharacterSceneAdapter.TryAdaptRest(document, path, Path.GetFileName(path), out _, out var reason,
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

    /// <summary>The same document whose native source carries no shell.bin tables, as a build without them parses.</summary>
    private static NmtModelDocument WithoutTheShell(NmtModelDocument document)
    {
        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        var copy = new NmtModelDocument
        {
            Name = document.Name, PreserveVertexNormals = document.PreserveVertexNormals, SourceKind = document.SourceKind,
            NativeSource = native with { SpiderManShell = null }, TriangleCount = document.TriangleCount
        };
        copy.Scenes.AddRange(document.Scenes);
        copy.Nodes.AddRange(document.Nodes);
        copy.Meshes.AddRange(document.Meshes);
        copy.Skeletons.AddRange(document.Skeletons);
        copy.PerspectiveCameras.AddRange(document.PerspectiveCameras);
        copy.Animations.AddRange(document.Animations);
        copy.Materials.AddRange(document.Materials);
        copy.Textures.AddRange(document.Textures);
        copy.NativeMetadata.AddRange(document.NativeMetadata);
        copy.VisibilityGroups.AddRange(document.VisibilityGroups);
        return copy;
    }
}
