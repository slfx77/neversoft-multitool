using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Thps3ProModelImporterTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("demoness", 3135)]
    [InlineData("glifberg", 3001)]
    public void NativeOutfitUsesAuthoredPrelightAndOmitsFullyMaskedDraws(string id, int triangles)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var roster = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3", "Scripts", "skater_profile.qb");
        Assert.SkipWhen(!File.Exists(roster), "Retail THPS3 PS2 roster unavailable.");
        var source = new FileSystemAssetSource(roster);
        var token = TestContext.Current.CancellationToken;
        var model = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = id, SourceKind = ModelSourceKind.RenderWareDff,
            Thps3SkaterId = id, CancellationToken = token
        });
        Assert.True(DffPs2SkinSceneAdapter.TryAdapt(model, source.DisplayName, out var scene, out var reason, token), reason);
        var draws = scene.Meshes.SelectMany(mesh => mesh.Primitives).ToArray();
        Assert.Equal(triangles, draws.Sum(p => p.Indices.Count / 3));
        if (id == "glifberg")
        {
            const string watch = "CS_NN_Watch01.png";
            Assert.Contains(model.Materials, m => m.Name == watch);
            Assert.DoesNotContain(scene.Materials, m => m.Name == watch);
            Assert.All(draws, p => Assert.All(p.Vertices, v => Assert.Equal(new Vector4(0, 0, 0, 1), v.Color)));
            return;
        }
        var colors = new HashSet<Vector4>();
        foreach (var name in new[] { "NN_Demon_Star.png", "NN_Demon_candle.png" })
        {
            var original = Assert.Single(model.Meshes[0].Primitives, p => model.Materials[p.MaterialIndex].Name == name);
            var drawn = Assert.Single(draws, p => scene.Materials[p.MaterialIndex!.Value].Name == name);
            Assert.Equal(original.Vertices.Select(v => v.Color), drawn.Vertices.Select(v => v.Color));
            colors.UnionWith(drawn.Vertices.Select(v => v.Color));
        }
        Assert.True(colors.SetEquals([new Vector4(128, 128, 128, 255) / 255, new Vector4(255, 244, 173, 255) / 255]));
    }

    [CorpusTheory]
    [InlineData("dick", "glasses/", 49, 46, 51, "CS_NN_glassessyle01.png")]
    [InlineData("koston", "torso/", 191, 172, 122, "CS_NH_shirt.png", "CS_NH_sleeve_short.png")]
    [InlineData("rowley", "socks/", 191, 95, 95, "CS_NN_Socks_low01.png")]
    public void CustomOutfitColorAppliesToTheRegisteredPartsTintablePasses(string id, string part, int red,
        int green, int blue, params string[] expectedNames)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var roster = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3", "Scripts", "skater_profile.qb");
        Assert.SkipWhen(!File.Exists(roster), "Retail THPS3 PS2 roster unavailable.");
        var source = new FileSystemAssetSource(roster);
        var reads = new List<string>();
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = id, SourceKind = ModelSourceKind.RenderWareDff,
            Thps3SkaterId = id, CancellationToken = TestContext.Current.CancellationToken,
            Thps3SourceRead = (path, _) => reads.Add(path)
        });
        Assert.Contains("scripts/casmenu.qb", reads);
        var native = Assert.IsType<RenderWareDffNativeSource>(document.NativeSource);
        var original = Assert.Single(native.Clump.Geometries.Zip(native.GeometryTextures!), pair => pair.Second.NamePrefix == part);
        var tint = new Vector4(red, green, blue, 255) / 255f;
        Assert.Equal(tint, original.Second.SkaterColor);
        Assert.Equal(expectedNames, document.Materials.Where(material => material.BaseColor == tint).Select(material => material.Name));
        var protectedPasses = original.First.Materials.Where(material => material.NeversoftMaterial?.PassHeader3 != 0);
        Assert.All(protectedPasses, material => Assert.Null(original.Second.ColorOverride(material)));
        Assert.True(DffPs2SkinSceneAdapter.TryAdapt(document, source.DisplayName, out var scene, out var reason,
            TestContext.Current.CancellationToken), reason);
        Assert.All(expectedNames, name => Assert.Contains(scene.Materials,
            material => material.Name == name && material.BaseColor == tint && material.Texture is not null));
    }

    [CorpusTheory]
    [InlineData("caballero", 198)]
    [InlineData("carrera", 193)]
    public void HeadCallbackModulatesOnlyTheSelectedSkinAndHeadMaterialPasses(string skater, int tone)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var roster = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3", "Scripts", "skater_profile.qb");
        Assert.SkipWhen(!File.Exists(roster), "Retail THPS3 PS2 roster unavailable.");
        var source = new FileSystemAssetSource(roster);
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = skater, SourceKind = ModelSourceKind.RenderWareDff,
            Thps3SkaterId = skater, CancellationToken = token
        });
        var native = Assert.IsType<RenderWareDffNativeSource>(document.NativeSource);
        var owners = native.GeometryTextures!;
        Assert.Equal(["body/", "head/"], owners.Where(owner => owner.SkaterColor.HasValue)
            .Select(owner => owner.NamePrefix).Order());
        var materialIndex = 0;
        var tinted = new HashSet<string>();
        var blendMaterials = BlendPackageManifest.FromDocument(document, "skater.blend").Materials;
        foreach (var (geometry, owner) in native.Clump.Geometries.Zip(owners))
        {
            foreach (var material in geometry.Materials)
            {
                var expected = new Vector4(material.R, material.G, material.B, material.A) / 255f;
                var hasTone = owner.SkaterColor.HasValue && material.NeversoftMaterial?.PassHeader3 == 0;
                if (hasTone)
                {
                    expected = new Vector4(tone, tone, tone, 255f) / 255f;
                    tinted.Add(owner.NamePrefix);
                }
                var blend = blendMaterials[materialIndex];
                var metadata = Assert.Single(blend.NativeMetadata, m => Equals(m["kind"], "rw_gs_alpha"));
                Assert.Equal(hasTone, metadata.TryGetValue("skaterColorOverride", out var applied) && Equals(applied, true));
                Assert.Equal([expected.X, expected.Y, expected.Z, expected.W], blend.BaseColor);
                Assert.Equal(expected, document.Materials[materialIndex++].BaseColor);
            }
        }
        Assert.Equal(["body/", "head/"], tinted.Order());
        Assert.Equal(materialIndex, document.Materials.Count);
    }

    [CorpusTheory]
    [InlineData("steamer", "CS_NH_steamer_hair.png")]
    [InlineData("caballero", "CS_NH_caballero_head.png")]
    [InlineData("lasek", "CS_NH_Lasek_head_32.png")]
    [InlineData("mullen", "CS_NH_mullen_head.png")]
    [InlineData("muska", "CS_NN_Muska_BoomBox.png")]
    public void RetailOutfitDrawsItsSourceAlphaPass(string id, string textureName)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var roster = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3", "Scripts", "skater_profile.qb");
        Assert.SkipWhen(!File.Exists(roster), "Retail THPS3 PS2 roster unavailable.");
        var source = new FileSystemAssetSource(roster);
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = id, SourceKind = ModelSourceKind.RenderWareDff,
            Thps3SkaterId = id, CancellationToken = token
        });
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, roster, out var scene, out var reason, token), reason);
        Assert.Equal(document.TriangleCount, scene.Meshes.SelectMany(mesh => mesh.Primitives).Sum(p => p.Indices.Count / 3));
        Assert.Contains(scene.Materials, material => material.ExtrasJson == DffPs2SkinSceneAdapter.SourceAlphaDecal &&
            material.Texture is { } binding && scene.Images[binding.ImageIndex].Name.Equals(textureName, StringComparison.OrdinalIgnoreCase));
    }

    [CorpusTheory]
    [InlineData("slater")]
    [InlineData("wolverine")]
    [InlineData("maul", 75, 90)]
    [InlineData("eyeball", 35)]
    public void RetailGuestKeepsEveryFaceAndItsAuthoredFixedBlendFactors(string id, params int[] expectedFactors)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var roster = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3", "Scripts", "skater_profile.qb");
        Assert.SkipWhen(!File.Exists(roster), "Retail THPS3 PS2 roster unavailable.");
        var source = new FileSystemAssetSource(roster);
        var token = TestContext.Current.CancellationToken;
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = id, SourceKind = ModelSourceKind.RenderWareDff,
            Thps3SkaterId = id, CancellationToken = token
        });
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(document, roster, out var scene, out var reason, token), reason);
        Assert.Equal(document.TriangleCount, scene.Meshes.SelectMany(mesh => mesh.Primitives).Sum(p => p.Indices.Count / 3));
        var factors = new List<int>();
        foreach (var material in scene.Materials)
        {
            if (material.ExtrasJson is not { } extras) continue;
            Assert.True(DffPs2SkinBlend.TryReadFactor(extras, out var factor));
            if (factor != DffPs2SkinBlend.FragmentAlpha) factors.Add(checked((int)factor));
        }
        Assert.Equal(expectedFactors, factors.Order());
    }

    [CorpusTheory]
    [InlineData("margera", "cas_male", "head_s_margera.skn")]
    [InlineData("muska", "cas_male", "muska_boombox.skn")]
    [InlineData("ollie", "cas_secret", "ollie_sign.skn")]
    [InlineData("demoness", "cas_secret", "demoness_star.skn")]
    public void NamedProfileKeepsTheSelectedPartsOwnInverseBindMatrices(string skater, string archive, string name)
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var install = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3");
        var roster = Path.Combine(install, "Scripts", "skater_profile.qb");
        var part = Path.Combine(install, "pre", archive, "models", "skater_m", name);
        Assert.SkipWhen(!File.Exists(roster) || !File.Exists(part), "Retail THPS3 PS2 roster or costume part unavailable.");
        var source = new FileSystemAssetSource(roster);
        var model = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = skater, SourceKind = ModelSourceKind.RenderWareDff,
            Thps3SkaterId = skater, CancellationToken = TestContext.Current.CancellationToken
        });
        var original = Assert.Single(RwDffFile.Parse(part).Atomics).SkinData!;
        var binds = original.Bones.Select(bone => bone.InverseBindMatrix).ToArray();
        var canonical = Assert.Single(model.Skeletons).Bones;
        Assert.False(binds.SequenceEqual(canonical.Select(bone => bone.InverseBindMatrix)));
        Assert.Equal(original.Bones.Select(bone => (uint)bone.Id), canonical.Select(bone => bone.NativeChecksum));
        Assert.Contains(Assert.Single(model.Meshes).Primitives,
            primitive => primitive.Skin?.InverseBindMatrices?.SequenceEqual(binds) == true);
    }

    [CorpusFact]
    public void RetailTonyImportsHisSelectedOutfitArtworkRigBodyShapeAndGameplayIdle()
    {
        const string build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";
        var install = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build), "SKATE3");
        var roster = Path.Combine(install, "Scripts", "skater_profile.qb");
        Assert.SkipWhen(!File.Exists(roster), "Retail THPS3 PS2 roster unavailable.");
        var source = new FileSystemAssetSource(roster);
        var reads = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var model = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = "hawk", SourceKind = ModelSourceKind.RenderWareDff,
            Thps3SkaterId = "hawk", CancellationToken = TestContext.Current.CancellationToken,
            Thps3SourceRead = (path, _) => reads.Add(path)
        });

        Assert.Equal(2913, model.TriangleCount);
        var skeleton = Assert.Single(model.Skeletons);
        Assert.Equal(29, skeleton.Bones.Count);
        Assert.Equal(1.03f, Vector3.TransformNormal(Vector3.UnitX, skeleton.RootTransform).Length());
        var loaded = Assert.IsType<RenderWareDffNativeSource>(model.NativeSource);
        Assert.Equal([350, 567, 1648, 348], loaded.Clump.Geometries.Select(geometry => geometry.Triangles.Length));
        Assert.InRange(Vector3.Distance(loaded.Clump.Geometries[2].Vertices[0],
            new(2.2211979f, -5.2009706f, 14.09730f)), 0f, 0.00003f);
        var animation = Assert.Single(model.Animations);
        Assert.Equal(Thps3SkaterIdleSource.ClipName, animation.Name);
        var original = Assert.Single(loaded.SkaAnimations).Animation;
        Assert.Equal(1.0666667f, original.Duration);
        Assert.Equal(29, original.BoneTracks.Length);
        Assert.Contains(reads, path => path.Equals("anims/skater_m/skater_m_Idle.ska", StringComparison.OrdinalIgnoreCase));
        Assert.True(DffSkinnedSceneAdapter.TryAdaptForNativePreview(model, source.DisplayName, out var scene,
            out var refusal, TestContext.Current.CancellationToken), refusal);
        Assert.True(DffPs2SkinSceneAdapter.CanCaptureIdleThumbnail(scene));
        foreach (var clipIndex in new int?[] { 0, null })
        {
            var sample = new SceneCaptureState(scene.DefaultSceneIndex, 96, 96,
                CameraPose.LookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY),
                CameraLens.Orthographic(2, .01f, 100), Vector3.Zero, Vector3.UnitY, Vector3.One, 1,
                false, clipIndex, clipIndex.HasValue ? 0.5f : 0, 0);
            Assert.True(DffSkaAnimationAdmission.CanCapture(model, scene, sample));
        }
        Assert.Equal(2913, scene.Meshes.Sum(mesh => mesh.Primitives.Sum(primitive => primitive.Indices.Count / 3)));
        var drawnMaterials = Assert.Single(scene.Meshes).Primitives
            .Select(primitive => scene.Materials[primitive.MaterialIndex!.Value]).ToArray();
        var shirt = Array.FindIndex(drawnMaterials, material => material.Name == "CS_NH_shirt.png");
        Assert.True(shirt >= 0);
        Assert.Equal(["CS_NH_shirt.png", "CS_NH_sleeve_short.png", "CS_NH_logo_none.png", "CS_NH_logo_none2.png"],
            drawnMaterials.Skip(shirt).Take(4).Select(material => material.Name));
        Assert.Equal(["CS_NH_logo_none.png", "CS_NH_logo_none2.png"], drawnMaterials
            .Where(material => material.ExtrasJson == DffPs2SkinSceneAdapter.SourceAlphaDecal).Select(material => material.Name));

        (string Material, string Image)[] replacements =
        [
            ("CS_NH_shirt.png", "skater_m/CS_NH_hawk_shirt.png"),
            ("CS_NH_sleeve_short.png", "skater_m/CS_NH_hawk_sleeve.png"),
            ("CS_NH_logo_none.png", "skater_m/CS_NH_logo_quicksilver.png"),
            ("CS_NH_logo_none2.png", "logos/Sht_hawkapp01.png"),
            ("CS_NH_cargoshorts.png", "skater_m/CS_NH_hawk_shorts.png"),
            ("hawk_shoe.png", "skater_m/cs_nh_hawk_shoe.png"),
            ("CS_NH_griptape.png", "boards/HawkG01.png"),
            ("CS_NH_board.png", "boards/HawkB01.png")
        ];
        foreach (var (name, image) in replacements)
        {
            var material = Assert.Single(model.Materials, item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            var texture = model.Textures[Assert.IsType<int>(material.TextureIndex)];
            var path = Assert.IsType<string>(FileSystemAssetSource.FindRelativeFile(install, "textures/" + image));
            Assert.Equal(File.ReadAllBytes(path), texture.PngBytes);
        }
    }
}
