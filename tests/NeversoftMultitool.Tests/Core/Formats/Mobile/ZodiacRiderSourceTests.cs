// SPDX-License-Identifier: 0BSD
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;
using SharpGLTF.Schema2;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using SceneInterpolation = Slfx77.Multitool.Core.Models.SceneInterpolation;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacRiderSourceTests(TestPaths paths)
{
    [CorpusFact]
    public async Task FolderAndArchiveRiderUseTheSameOriginalPreviewAndExportModel()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2005-4-5, Zodiac - Final)", "THSL.dat");
        Assert.SkipWhen(path is null, "Retail THPS4 Zodiac archive unavailable.");
        var token = TestContext.Current.CancellationToken;
        await using var session = new BrowserSession();
        await session.ReplaceAsync(new FolderAssetSource(Path.GetDirectoryName(path)!), token);
        await using var folder = new ExploreSourceLifetime(session.Current!);
        var folderArchive = ZodiacLevelCatalog.OpenFolderArchive(path, folder, token);
        Assert.NotNull(folderArchive);
        var folderMember = ZodiacRiderNativeSource.Find(folderArchive);
        Assert.NotNull(folderMember);
        var reference = folder.GetReference(folderMember);
        folder.CompleteScan();
        await using var lease = folder.AcquireLease();

        await session.ReplaceAsync(new ExploreArchiveSource(path), token);
        await folder.DisposeAsync();
        await using var direct = new ExploreSourceLifetime(session.Current!);
        var archive = direct.BorrowArchive();
        Assert.NotNull(archive);
        var directMember = ZodiacRiderNativeSource.Find(archive);
        Assert.NotNull(directMember);
        Assert.Equal(reference, direct.GetReference(directMember));

        const int outfit = 29;
        var prepared = Parse(folderMember, token, outfit: outfit);
        var exported = Parse(directMember, token, outfit: outfit);
        Assert.Equal("zodiac_outfit_29", prepared.Name);
        Assert.Equal(217, prepared.TriangleCount);
        Assert.Equal(prepared.TriangleCount, exported.TriangleCount);
        Assert.Equal(Assert.Single(prepared.Textures).PngBytes, Assert.Single(exported.Textures).PngBytes);

        Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(prepared, folderMember.DisplayName,
            out var scene, out var reason, token), reason);
        Assert.Equal("Zodiac", scene!.SourceFormat);
        Assert.Single(scene.Images);
        using var extras = JsonDocument.Parse(scene.ExtrasJson!);
        Assert.Equal(outfit, extras.RootElement.GetProperty("neversoftZodiacOutfitIndex").GetInt32());
        Assert.Equal(0, extras.RootElement.GetProperty("neversoftZodiacBoardIndex").GetInt32());
        var (glb, triangles) = ModelExportService.BuildGlbBytes(exported);
        Assert.NotEmpty(glb!);
        Assert.Equal(prepared.TriangleCount, triangles);
    }

    [CorpusFact]
    public void ModelsClipDiscoveryAndExportUseTheRetailZodiacTickRemap()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2005-4-5, Zodiac - Final)", "THSL.dat");
        Assert.SkipWhen(path is null, "Retail THPS4 Zodiac archive unavailable.");
        var token = TestContext.Current.CancellationToken;
        var archive = ArchiveAssetBackend.TryOpen(path)!;
        using var fileSystem = archive.FileSystem;
        var source = ZodiacRiderNativeSource.Find(archive)!;
        var probes = AnimationDiscovery.FindForCharacter(source, null, token);
        Assert.Equal(202, probes.Count);
        var probe = Assert.Single(probes, item => item.Source is GbaAnimationSource { ClipIndex: 146 });
        Assert.Equal(38, probe.FrameCount);
        Assert.Equal(37f / 30f, probe.DurationSec);
        Assert.Same(source, Assert.IsType<GbaAnimationSource>(probe.Source).ModelSource);

        var document = Parse(source, token, 146);
        Assert.Equal(212, document.TriangleCount);
        var channel = Assert.Single(document.Animations).MorphChannel!;
        Assert.Equal(ModelAnimationInterpolation.Step, channel.Interpolation);
        Assert.Equal(Enumerable.Range(0, 38).Select(tick => tick / 30f), channel.Times);
        Assert.True(GbaMorphSceneAdapter.TryAdaptForNativePreview(document, source.DisplayName, 146,
            out var scene, out var reason, token), reason);
        Assert.Equal("Zodiac", scene!.SourceFormat);
        Assert.Equal(SceneInterpolation.Step, Assert.Single(Assert.Single(scene.Animations).MorphTracks).Interpolation);
        var authored = ZodiacModelPose.TryCreate(ZodiacRiderNativeSource.ReadModel(source, token).Data)!;
        var mesh = Assert.Single(document.Meshes);
        for (var tick = 0; tick < 38; tick++)
        {
            var sourcePoints = authored.ReadGlbFrame(4128 + tick, token);
            var weights = channel.Weights.AsSpan(tick * channel.TargetCount, channel.TargetCount);
            var target = weights.IndexOf(1f);
            foreach (var primitive in mesh.Primitives)
            {
                for (var corner = 0; corner < primitive.Vertices.Length; corner++)
                {
                    var position = primitive.Vertices[corner].Position;
                    if (target >= 0)
                    {
                        position += primitive.MorphTargets![target].PositionDeltas[corner];
                    }
                    Assert.Contains(sourcePoints, expected =>
                        System.Numerics.Vector3.Distance(expected, position) < 0.00002f);
                }
            }
        }

        var (bytes, triangles) = ModelExportService.BuildGlbBytes(document);
        Assert.True(triangles > 0);
        using var stream = new MemoryStream(bytes!, writable: false);
        var glb = ModelRoot.ReadGLB(stream);
        var sampler = Assert.Single(Assert.Single(glb.LogicalAnimations).Channels).GetMorphSampler();
        Assert.Equal(AnimationInterpolationMode.STEP, sampler.InterpolationMode);
        Assert.Equal(channel.Times, sampler.GetLinearKeys().Select(key => key.Key));

        var alternate = GbaClipExportOperation.BuildDocument(source, source.EntryName, "zodiac_outfit_29", 146,
            token, ModelSourceKind.ZodiacRider, zodiacOutfitIndex: 29);
        Assert.Equal(217, alternate.TriangleCount);
        Assert.Equal(channel.Times, Assert.Single(alternate.Animations).MorphChannel!.Times);
        Assert.False(Assert.Single(document.Textures).PngBytes!.AsSpan()
            .SequenceEqual(Assert.Single(alternate.Textures).PngBytes));

        AssertOpeningPose(source, outfit: 0, document, token);
        AssertOpeningPose(source, outfit: 29, alternate, token);
    }

    private static void AssertOpeningPose(ArchiveAssetSource source, int outfit, ModelDocument animated,
        CancellationToken token)
    {
        var pose = ZodiacRiderNativeSource.ReadOpeningPose(source, outfit, token);
        Assert.Empty(pose.Animations);
        Assert.Equal(animated.TriangleCount, pose.TriangleCount);
        Assert.Equal(Assert.Single(animated.Textures).PngBytes, Assert.Single(pose.Textures).PngBytes);
        var expected = Assert.Single(animated.Meshes).Primitives.SelectMany(primitive => primitive.Vertices)
            .Select(vertex => vertex.Position);
        var actual = Assert.Single(pose.Meshes).Primitives.SelectMany(primitive => primitive.Vertices)
            .Select(vertex => vertex.Position);
        Assert.Equal(expected, actual);
        Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(pose, source.DisplayName,
            out var scene, out var reason, token), reason);
        using var extras = JsonDocument.Parse(scene!.ExtrasJson!);
        Assert.Equal(146, extras.RootElement.GetProperty("neversoftZodiacClipIndex").GetInt32());
        Assert.Equal(outfit, extras.RootElement.GetProperty("neversoftZodiacOutfitIndex").GetInt32());
    }

    private static ModelDocument Parse(ArchiveAssetSource source, CancellationToken token, int? clipIndex = null,
        int outfit = 0) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            SourceKind = ModelSourceKind.ZodiacRider,
            OutputStem = "zodiac_hawk",
            ZodiacAnimationIndex = clipIndex,
            ZodiacOutfitIndex = outfit,
            CancellationToken = token
        });
}
