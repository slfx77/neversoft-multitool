// SPDX-License-Identifier: 0BSD
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThawJ2MeLevelCatalogTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's American Wasteland (2005-11-9, J2ME - Final; 1.0.83-1330e9a8)", false)]
    [InlineData("Tony Hawk's American Wasteland (2005-10-28, J2ME - Final; 1.2.67)", true)]
    public void OriginalJarAndLooseChunksUseTheSameAuthoredScenesAndPng(string build, bool animated)
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "", build);
        var package = MobileCorpus.PackageIn(install);
        var primaryPath = Path.Combine(install, "Contents", "game.0");
        var loaderPath = Path.Combine(install, "Contents", "i.class");
        Assert.SkipUnless(File.Exists(package) && File.Exists(primaryPath) && File.Exists(loaderPath),
            "Original American Wasteland handset media unavailable.");
        var token = TestContext.Current.CancellationToken;
        Assert.True(ThawJ2MeLevelCatalog.ContainsScenes(package, token));

        using var jar = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(jar);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(jar);
        Assert.NotNull(backend);
        var primary = Assert.Single(backend.FindAllByName("game.0"));
        using var nested = jar.TryOpenNested(primary, token);
        using var looseArchive = ArchiveFileSystem.TryOpen(primaryPath);
        Assert.NotNull(nested);
        Assert.NotNull(looseArchive);

        var catalog = new ThawJ2MeLevelCatalog();
        var packedRows = catalog.ReadArchive(backend, primary, nested, token);
        var looseRows = catalog.ReadLoose(primaryPath, looseArchive, token);
        Assert.Equal(["member_025", "member_027", "member_029"], packedRows.Select(row => row.MemberSelection));
        Assert.Equal(packedRows.Select(row => row.MemberSelection), looseRows.Select(row => row.MemberSelection));
        Assert.All(packedRows, row => Assert.Same(primary, Assert.IsType<ArchiveAssetSource>(row.Member).Entry));
        Assert.All(looseRows, row => Assert.Equal(primaryPath, row.Member.FileSystemPath));

        var original = ThawGraphBundleFile.Parse(JamdatArchive.ReadData(primaryPath), File.ReadAllBytes(loaderPath),
            token: token);
        var members = new[] { 25, 27, 29 };
        for (var i = 0; i < members.Length; i++)
        {
            var expected = ThawSceneRenderer.Render(original, members[i], token);
            foreach (var row in new[] { packedRows[i], looseRows[i] })
            {
                Assert.Equal(animated, row.SupportsNativeAnimation);
                var image = row.Render(Level2DLayer.Art, token);
                Assert.NotNull(image);
                Assert.Equal((expected.Viewport.Width, expected.Viewport.Height), (image.Value.Width, image.Value.Height));
                Assert.Equal(expected.Pixels, image.Value.Rgba);
            }
        }

        var folder = Directory.CreateTempSubdirectory("nmt-thaw-handset-");
        try
        {
            var expected = ThawSceneRenderer.Render(original, 25, token);
            var target = Path.Combine(folder.FullName, "level.png");
            Assert.Equal((expected.Viewport.Width, expected.Viewport.Height),
                packedRows[0].ExportPng(target, Level2DLayer.Art, token));
            using var image = Image.Load<Rgba32>(target);
            var pixels = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(pixels);
            Assert.Equal(expected.Pixels, pixels);

            if (animated)
            {
                CheckTimedScene(packedRows[0], looseRows[0], folder.FullName, primaryPath, token);
                CheckMissingCallerFallback(folder.FullName, primaryPath, loaderPath, expected.Pixels, token);
            }
            else
            {
                Assert.Throws<ArgumentException>("milliseconds",
                    () => packedRows[0].RenderAtTime(Level2DLayer.Art, 375, token));
            }
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private static void CheckTimedScene(HandsetLevel2DSource packed, HandsetLevel2DSource loose,
        string output, string primaryPath, CancellationToken token)
    {
        var packedFrame = CheckFrame(packed, token);
        var looseFrame = CheckFrame(loose, token);
        Assert.Equal(packedFrame.Rgba, looseFrame.Rgba);

        var target = Path.Combine(output, "level-375ms.png");
        Assert.Equal((looseFrame.Width, looseFrame.Height),
            loose.ExportPngAtTime(target, Level2DLayer.Art, 375, token));
        using var image = Image.Load<Rgba32>(target);
        Assert.Equal((looseFrame.Width, looseFrame.Height), (image.Width, image.Height));
        var pixels = new byte[looseFrame.Rgba.Length];
        image.CopyPixelDataTo(pixels);
        Assert.Equal(looseFrame.Rgba, pixels);

        var caller = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(primaryPath)!, "h.class"));
        var alias = Path.Combine(output, "protected-caller-copy.png");
        File.WriteAllBytes(alias, caller);
        Assert.Throws<InvalidDataException>(() => loose.ExportPngAtTime(alias, Level2DLayer.Art, 375, token));
        Assert.Equal(caller, File.ReadAllBytes(alias));

        static Level2DRender CheckFrame(HandsetLevel2DSource row, CancellationToken token)
        {
            var origin = Assert.IsType<Level2DRender>(row.RenderAtTime(Level2DLayer.Art, 0, token));
            var looped = Assert.IsType<Level2DRender>(row.RenderAtTime(Level2DLayer.Art, 1500, token));
            Assert.Same(origin.Rgba, looped.Rgba);
            var moved = Assert.IsType<Level2DRender>(row.RenderAtTime(Level2DLayer.Art, 375, token));
            var repeated = Assert.IsType<Level2DRender>(row.RenderAtTime(Level2DLayer.Art, 1875, token));
            Assert.Same(moved.Rgba, repeated.Rgba);
            Assert.False(origin.Rgba.AsSpan().SequenceEqual(moved.Rgba));
            // Member 25 at 375 ms in the independent original instruction and pixel reference.
            Assert.Equal("8263fe315ae22c42d2afb8c374a8ee32de2512a95821c3b0df2732cdb7bf2ea9",
                Convert.ToHexStringLower(SHA256.HashData(moved.Rgba)));
            return moved;
        }
    }

    private static void CheckMissingCallerFallback(string output, string primaryPath, string loaderPath,
        byte[] expectedPixels, CancellationToken token)
    {
        var directory = Directory.CreateDirectory(Path.Combine(output, "missing-callers")).FullName;
        using (var first = File.OpenRead(primaryPath))
        {
            foreach (var chunk in JamdatArchive.GetChunkPaths(first, primaryPath))
            {
                File.Copy(chunk, Path.Combine(directory, Path.GetFileName(chunk)));
            }
        }
        File.Copy(loaderPath, Path.Combine(directory, "i.class"));
        var primary = Path.Combine(directory, "game.0");
        using var archive = ArchiveFileSystem.TryOpen(primary);
        Assert.NotNull(archive);
        var rows = new ThawJ2MeLevelCatalog().ReadLoose(primary, archive, token);
        Assert.Equal(["member_025", "member_027", "member_029"], rows.Select(row => row.MemberSelection));
        Assert.All(rows, row => Assert.False(row.SupportsNativeAnimation));
        var frame = Assert.IsType<Level2DRender>(rows[0].Render(Level2DLayer.Art, token));
        Assert.Equal(expectedPixels, frame.Rgba);
    }
}
