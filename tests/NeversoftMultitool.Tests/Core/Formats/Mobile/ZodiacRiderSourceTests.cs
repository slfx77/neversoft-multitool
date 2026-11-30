// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;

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

        var prepared = Parse(folderMember, token);
        var exported = Parse(directMember, token);
        Assert.Equal(212, prepared.TriangleCount);
        Assert.Equal(prepared.TriangleCount, exported.TriangleCount);
        Assert.Equal(Assert.Single(prepared.Textures).PngBytes, Assert.Single(exported.Textures).PngBytes);

        Assert.True(GbaMorphSceneAdapter.TryAdaptRestForNativePreview(prepared, folderMember.DisplayName,
            out var scene, out var reason, token), reason);
        Assert.Equal("Zodiac", scene!.SourceFormat);
        Assert.Single(scene.Images);
        var (glb, triangles) = ModelExportService.BuildGlbBytes(exported);
        Assert.NotEmpty(glb!);
        Assert.Equal(prepared.TriangleCount, triangles);
    }

    private static ModelDocument Parse(ArchiveAssetSource source, CancellationToken token) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            SourceKind = ModelSourceKind.ZodiacRider,
            OutputStem = "zodiac_hawk",
            CancellationToken = token
        });
}
