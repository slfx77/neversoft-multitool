// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;
using SceneDocument = Slfx77.Multitool.Core.Models.ModelDocument;
using SourceDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class Project8PspSkaterPortraitTests(TestPaths paths)
{
    private const string Final = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";
    private const string Revision = "Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)";
    private static readonly string[] Names =
    [
        "Tony Hawk", "Lyn-z Adams Hawkins", "Bob Burnquist", "Dustin Dollin", "Nyjah Huston", "Bam Margera",
        "Rodney Mullen", "Paul Rodriguez", "Ryan Sheckler", "Daewon Song", "Mike Vallely", "Stevie Williams",
        "Travis Barker", "Christian Hosoi", "Kevin Staab", "Zombie", "Jason Lee"
    ];

    [CorpusTheory]
    [InlineData(Final, false)]
    [InlineData(Final, true)]
    [InlineData(Revision, false)]
    [InlineData(Revision, true)]
    public void OriginalNamesAndIconsFromOneInstallOrDisc(string build, bool packed)
    {
        var install = Install(build);
        var usrdir = Path.Combine(install, "PSP_GAME", "USRDIR");
        var input = packed ? Path.Combine(usrdir, "datap.wad") : install;
        var token = TestContext.Current.CancellationToken;
        var actors = PspProject8SkaterPortraits.ReadInstall(input, token);
        Assert.Equal(Names, actors.Select(actor => actor.Name));
        Assert.All(actors, actor => Assert.True(actor.IsProject8 && actor.ModelOwner is null));
        var hawk = actors[0];
        Assert.Equal("hawk", hawk.Id);
        Assert.Contains("0xF8D64938", hawk.Artwork.DisplayName, StringComparison.Ordinal);
        Assert.Contains("0x8E353D74", actors[6].Artwork.DisplayName, StringComparison.Ordinal);
        var decoded = PspProject8SkaterPortraits.ReadImage(hawk.Artwork, token);
        Assert.Equal((128, 64), (decoded.Width, decoded.Height));
        // This entry is an unswizzled RGBA image. Compare its complete pixel payload from the retail zone.
        var zone = Path.Combine(usrdir, "datap", "worlds", "worldzones", "z_mainmenu", "z_mainmenu.pak.psp");
        using var source = File.OpenRead(zone);
        source.Position = 0x151950 + 32;
        var pixels = new byte[128 * 64 * 4];
        source.ReadExactly(pixels);
        Assert.Equal(pixels, decoded.Pixels.ToArray());
    }

    [CorpusTheory]
    [InlineData(Final, false)]
    [InlineData(Final, true)]
    [InlineData(Revision, false)]
    [InlineData(Revision, true)]
    public void PosedStockSkatersUseTheOriginalPspHeadRigAndClipToThePortrait(string build, bool packed)
    {
        var install = Install(build);
        var usrdir = Path.Combine(install, "PSP_GAME", "USRDIR");
        var source = packed ? Path.Combine(usrdir, "datap.wad") : install;
        var token = TestContext.Current.CancellationToken;
        var actors = PspProject8SkaterPortraits.ReadInstall(source, token, includePosedPortrait: true);
        if (packed)
        {
            var archive = ArchiveAssetBackend.TryOpen(source);
            Assert.NotNull(archive);
            using (archive.FileSystem)
            {
                var scanned = PspRemixSkaterPortraits.ReadArchive(archive, token);
                Assert.Equal(actors.Select(actor => actor.Project8PortraitModel), scanned.Select(actor => actor.Project8PortraitModel));
            }
        }
        Assert.Equal(Names, actors.Select(actor => actor.Name));
        Assert.Collection(actors,
            hawk => CheckPortrait(hawk, "hawk", "skater_pro/shaba_tonyhawk"),
            lyn => CheckPortrait(lyn, "adams", "skater_pro/shaba_adams", .90f),
            bob => CheckPortrait(bob, "burnquist", "skater_pro/shaba_burnquist"),
            dustin => CheckPortrait(dustin, "dollin", "skater_pro/shaba_dollin"),
            nyjah => CheckPortrait(nyjah, "huston", "skater_pro/shaba_nyjah", .77f),
            bam => CheckPortrait(bam, "margera", "skater_pro/shaba_bam"),
            rodney => CheckPortrait(rodney, "mullen", "skater_pro/shaba_mullen", .97f),
            paul => CheckPortrait(paul, "rodriguez", "skater_pro/shaba_rodriguez", .93f),
            ryan => CheckPortrait(ryan, "sheckler", "skater_pro/shaba_sheckler", .90f),
            daewon => CheckPortrait(daewon, "song", "skater_pro/shaba_song", .95f),
            mike => CheckPortrait(mike, "vallely", "skater_pro/shaba_mikev", .98f),
            stevie => CheckPortrait(stevie, "williams", "skater_pro/shaba_williams", .97f),
            travis => CheckPortrait(travis, "0x8c666dd4", "skater_pro/sec_barker"),
            christian => CheckPortrait(christian, "0x7366aba6", "skater_pro/shaba_hosoi"),
            kevin => CheckPortrait(kevin, "0xf5bd5eb3", "skater_pro/sec_Pro_Staab"),
            zombie => CheckPortrait(zombie, "zombie", "skater_pro/sec_zombie"),
            jason => CheckPortrait(jason, "0x64211e9c", "peds/goal_peds/gped_jasonlee/gped_jasonlee"));

        void CheckPortrait(PspRemixSkaterPortraits.Actor actor, string id, string skin, float scale = 1f)
        {
            Assert.Equal(id, actor.Id);
            var selection = Assert.IsType<PspProject8SkaterSelection>(actor.Project8PortraitModel);
            Assert.Equal(packed ? source : Path.Combine(usrdir, "datap"), actor.ModelOwner);
            Assert.Equal($"models/{skin}.skin.psp", selection.BodyPath, ignoreCase: true);
            Assert.Equal(scale, selection.ObjectScale);
            CheckHeadPose(actor, source, scale, token);
        }
    }

    private static void CheckHeadPose(PspRemixSkaterPortraits.Actor actor, string source, float scale, CancellationToken token)
    {
        var document = PspProject8SkaterPortraitModel.Build(actor, token);
        var rig = Assert.Single(document.Skeletons);
        Assert.Equal(Matrix4x4.CreateScale(scale), rig.RootTransform);
        Assert.Equal(52, rig.Bones.Count);
        Assert.Equal(0xDDEC28AFu, rig.Bones[30].NativeChecksum);
        Assert.Contains(document.Textures, texture => texture.PngBytes is { Length: > 0 });
        Assert.True(XbxShopSkaterSceneAdapter.TryAdapt(document, source, out var scene, out var reason, token), reason);
        Assert.Equal(XbxShopSkaterSceneAdapter.P8PspFormat, scene.SourceFormat);
        if (actor.Id is "adams" or "huston" or "hawk")
        {
            CheckBlendedTextureSampling(document, scene, actor.Id is "adams" or "huston");
        }
        Assert.Equal(document.Meshes.SelectMany(mesh => mesh.Primitives).Select(draw => (int?)draw.MaterialIndex),
            scene.Meshes.SelectMany(mesh => mesh.Primitives).Select(draw => draw.MaterialIndex));
        Assert.Equal(document.Meshes.SelectMany(mesh => mesh.Primitives).Select(draw => draw.Indices.Length),
            scene.Meshes.SelectMany(mesh => mesh.Primitives).Select(draw => draw.Indices.Count));
        var idle = Assert.Single(scene.Animations);
        Assert.Equal("Pro_Idle04a", idle.Name);
        Assert.InRange(idle.DurationSeconds.GetValueOrDefault(), 3.1666f, 3.1667f);
        var evaluator = XbxShopSkaterSceneAdapter.RetainsSourceMaterials(scene)
            ? ScenePoseEvaluator.CreateRetainingSourceMaterials(scene, token)
            : new ScenePoseEvaluator(scene, token);
        var pose = evaluator.CreateWorkspace(0, token);
        var head = Assert.Single(scene.Skins).JointNodeIndices[30];
        evaluator.EvaluateClip(pose, 0, 0, token);
        var initial = pose.WorldMatrices.Span[head];
        evaluator.EvaluateClip(pose, 0, .5f, token);
        Assert.NotEqual(initial, pose.WorldMatrices.Span[head]);
        var bounds = ScenePoseBounds.Measure(pose, token);
        Assert.NotNull(bounds);
        Assert.True(XbxShopSkaterPortrait.TryFrame(pose, bounds, 1, out var frame, token));
        Assert.InRange(frame.Lens.VerticalExtent, .1f, (bounds.Maximum.Y - bounds.Minimum.Y) * .6f);
        var headSkin = pose.GetSkinMatrices(0).Span[30];
        var front = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, headSkin));
        Assert.True(Vector3.Dot(-frame.Pose.Forward, front) > .85f);
    }

    private static void CheckBlendedTextureSampling(SourceDocument document, SceneDocument scene,
        bool verifyInheritedBias)
    {
        Assert.Contains(document.Materials, static material => material.AlphaMode == ModelAlphaMode.Blend);
        for (var index = 0; index < document.Materials.Count; index++)
        {
            var source = document.Materials[index];
            if (source.AlphaMode != ModelAlphaMode.Blend)
            {
                continue;
            }

            var ge = Assert.IsType<PspGeMaterialRenderMetadata>(Assert.Single(source.NativeMetadata));
            Assert.Equal(0x107u, ge.State.TextureFilter);
            var material = scene.Materials[index];
            Assert.Equal(SceneAlphaMode.Blend, material.AlphaMode);
            Assert.Equal(2f / 255f, material.BlendAlphaCutoff);
            var raster = Assert.IsType<SceneRenderState>(material.RenderState);
            var depth = Assert.IsType<SceneDepthState>(raster.Depth);
            Assert.True(depth.Test && depth.Write);
            Assert.Equal(SceneCompareFunction.LessEqual, depth.Compare);
            var order = Assert.IsType<SceneDrawOrder>(raster.DrawOrder);
            Assert.Equal(0, order.Priority);
            Assert.Equal(SceneDrawSort.Authored, order.Sort);
            var alpha = Assert.IsType<SceneAlphaTest>(raster.AlphaTest);
            Assert.Equal(SceneCompareFunction.GreaterEqual, alpha.Compare);
            Assert.Equal((double)(2f / 255f), alpha.Reference);
            Assert.Equal(2UL, alpha.RawReference);
            Assert.True(alpha.Evaluate(2f / 255f));
            Assert.False(alpha.Evaluate(float.BitDecrement(2f / 255f)));
            Assert.Equal(source.BaseColor, material.BaseColor);
            Assert.True(XbxShopSkaterSceneAdapter.RequiresOpaqueCapture(scene));
            var binding = Assert.IsType<SceneTextureBinding>(material.Texture);
            Assert.Equal(source.TextureIndex, binding.ImageIndex);
            var sampler = scene.Samplers[binding.SamplerIndex];
            Assert.Equal(SceneTextureFilter.LinearMipmapLinear, sampler.MinFilter);
            Assert.Equal(SceneTextureFilter.Linear, sampler.MagFilter);
            var bias = ge.AutomaticMipBias(PspProject8SkaterPortraitMetadata.InheritedTextureLevel);
            if (verifyInheritedBias)
            {
                Assert.Null(ge.State.TextureLevel);
                Assert.Equal(-0.5f, bias);
            }

            Assert.Equal(bias.GetValueOrDefault(), sampler.MipLodBias);

            var levels = document.Textures[binding.ImageIndex].NativePspMipLevels;
            Assert.NotNull(levels);
            Assert.Equal(4, levels.Count);
            var image = scene.Images[binding.ImageIndex];
            Assert.Equal(3, image.MipLevels.Count);
            Assert.Equal(levels[0].GetPngBytes(), image.CopyContent());
            for (var level = 1; level < levels.Count; level++)
            {
                var expected = levels[level];
                var actual = image.MipLevels[level - 1];
                Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
                Assert.Equal(expected.GetPngBytes(), actual.CopyContent());
            }
        }
    }

    [CorpusFact]
    public async Task PublicThumbnailCommandKeepsOriginalMenuArt()
    {
        var source = Path.Combine(Install(Revision), "PSP_GAME", "USRDIR", "datap.wad");
        var temp = Directory.CreateTempSubdirectory("nmt-p8-psp-cards-");
        try
        {
            var command = ActorThumbnailsCommand.Create().Parse([source, "-o", temp.FullName, "--size", "128"]);
            Assert.Empty(command.Errors);
            var result = await command.InvokeAsync(new InvocationConfiguration
            {
                Output = TextWriter.Null,
                Error = TextWriter.Null,
                EnableDefaultExceptionHandler = false
            }, TestContext.Current.CancellationToken);
            Assert.Equal(0, result);
            Assert.Equal(Names.Length, Directory.GetFiles(temp.FullName, "*.png").Length);
            using var image = await Image.LoadAsync<Rgba32>(Path.Combine(temp.FullName, "hawk.png"),
                TestContext.Current.CancellationToken);
            Assert.Equal((128, 64), (image.Width, image.Height));
            Assert.Equal(new Rgba32(204, 176, 147, 255), image[95, 1]);
        }
        finally
        {
            temp.Delete(true);
        }
    }

    [CorpusFact]
    public async Task PublicThumbnailCommandKeepsSeparateRostersFromNestedInstalls()
    {
        var temp = Directory.CreateTempSubdirectory("nmt-p8-psp-collection-");
        try
        {
            var collection = temp.CreateSubdirectory("games");
            var output = temp.CreateSubdirectory("portraits");
            const string levels = "pak/qb.pak/scripts/game/levels.qb.psp";
            const string menuZone = "worlds/worldzones/z_mainmenu/z_mainmenu.pak.psp";
            string[] packed = [levels, "pak/qb.pak.psp", "pak/qb.pab.psp", menuZone];
            string[] expanded =
            [
                levels,
                "pak/qb.pak/scripts/game/skater/skater_profile.qb.psp",
                "pak/qb.pak/scripts/game/menu/skateshop.qb.psp",
                menuZone
            ];
            foreach (var build in new[] { Final, Revision })
            {
                var source = Path.Combine(Install(build), "PSP_GAME", "USRDIR", "datap");
                var destination = collection.CreateSubdirectory(Path.Combine(paths.ResolveBuildName(build), "datap"));
                foreach (var file in build == Final ? packed : expanded)
                {
                    var target = Path.Combine(destination.FullName, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(Path.Combine(source, file), target);
                }
            }

            var token = TestContext.Current.CancellationToken;
            var command = ActorThumbnailsCommand.Create().Parse([collection.FullName, "-o", output.FullName, "--size", "128"]);
            Assert.Empty(command.Errors);
            using var errors = new StringWriter(CultureInfo.InvariantCulture);
            var result = await command.InvokeAsync(new InvocationConfiguration
            {
                Output = TextWriter.Null,
                Error = errors,
                EnableDefaultExceptionHandler = false
            }, token);
            Assert.True(result == 0, errors.ToString());
            Assert.Equal(2 * Names.Length, Directory.GetFiles(output.FullName, "*.png", SearchOption.AllDirectories).Length);
            var hawk = Directory.GetFiles(output.FullName, "hawk.png", SearchOption.AllDirectories);
            Assert.Equal(2, hawk.Length);
            foreach (var portrait in hawk)
            {
                using var image = await Image.LoadAsync<Rgba32>(portrait, token);
                Assert.Equal((128, 64), (image.Width, image.Height));
            }
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private string Install(string name)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Project 8 PSP corpus unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(name));
        Assert.SkipUnless(Directory.Exists(install), "Original Project 8 PSP build unavailable.");
        return install;
    }
}
