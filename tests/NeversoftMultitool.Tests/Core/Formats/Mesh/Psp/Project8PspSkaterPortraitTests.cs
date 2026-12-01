// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.Models;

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
        var posed = actors.Where(actor => actor.Project8PortraitModel is not null).ToArray();
        Assert.Collection(posed,
            hawk => CheckPortrait(hawk, "hawk", "skater_pro/shaba_tonyhawk", "Pro_Hawk", "mv_Shaba_Pro_Hawk"),
            lyn => CheckPortrait(lyn, "adams", "skater_pro/shaba_adams", "Pro_Adams", "mv_Shaba_Pro_Adams", .90f),
            bob => CheckPortrait(bob, "burnquist", "skater_pro/shaba_burnquist", "Pro_Burnquist", "mv_Shaba_Pro_Burnquist"),
            dustin => CheckPortrait(dustin, "dollin", "skater_pro/shaba_dollin", "Pro_Dollin", "mv_Shaba_Pro_Dollin"),
            nyjah => CheckPortrait(nyjah, "huston", "skater_pro/shaba_nyjah", "Pro_Huston", "mv_Shaba_Pro_Nyjah", .77f),
            bam => CheckPortrait(bam, "margera", "skater_pro/shaba_bam", "Pro_Margera", "mv_Shaba_Pro_Bam"),
            rodney => CheckPortrait(rodney, "mullen", "skater_pro/shaba_mullen", "Pro_Mullen", "mv_Shaba_Pro_Mullen", .97f),
            paul => CheckPortrait(paul, "rodriguez", "skater_pro/shaba_rodriguez", "Pro_Rodriguez", "mv_Shaba_Pro_rodriguez", .93f),
            ryan => CheckPortrait(ryan, "sheckler", "skater_pro/shaba_sheckler", "Pro_Sheckler", "mv_Shaba_Pro_Sheckler", .90f),
            daewon => CheckPortrait(daewon, "song", "skater_pro/shaba_song", "Pro_Daewon", "mv_Shaba_Pro_Song", .95f),
            stevie => CheckPortrait(stevie, "williams", "skater_pro/shaba_williams", "Pro_Williams", "mv_Shaba_Pro_Williams", .97f),
            travis => CheckPortrait(travis, "0x8c666dd4", "skater_pro/sec_barker", "Travis Barker", "mv_Shaba_Barker"),
            jason => CheckPortrait(jason, "0x64211e9c", "peds/goal_peds/gped_jasonlee/gped_jasonlee",
                "Jason Lee", "mv_Ped_GoalPed_Jasonlee"));

        void CheckPortrait(PspRemixSkaterPortraits.Actor actor, string id, string skin, string modelName, string modelProfile,
            float scale = 1f)
        {
            Assert.Equal(id, actor.Id);
            var selection = Assert.IsType<PspProject8SkaterSelection>(actor.Project8PortraitModel);
            Assert.Equal(packed ? source : Path.Combine(usrdir, "datap"), actor.ModelOwner);
            Assert.Equal($"models/{skin}.skin.psp", selection.BodyPath, ignoreCase: true);
            Assert.Equal(modelName, selection.ModelName);
            Assert.Equal(modelProfile, selection.ModelProfile);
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
        Assert.Equal("Ped_M_Idle1", Assert.Single(scene.Animations).Name);
        var evaluator = XbxShopSkaterSceneAdapter.KeepsAuthoredBackFaceNormals(scene)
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

    private string Install(string name)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Project 8 PSP corpus unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(name));
        Assert.SkipUnless(Directory.Exists(install), "Original Project 8 PSP build unavailable.");
        return install;
    }
}
