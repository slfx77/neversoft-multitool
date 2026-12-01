// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgJ2MeLevelCatalogTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("5d860c0bc476b42595ec6aaa6852e9e1ad3e692838dd88adf3795e119474d066", 9)]
    [InlineData("06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e", 12)]
    public async Task OriginalAndNestedPackagesExposeTheSameAreasAndRider(string identity, int areaCount)
    {
        var original = MobileCorpus.Package(paths.SampleBuildsDir, identity);
        Assert.SkipUnless(File.Exists(original), "Proving Ground handset corpus unavailable.");
        var token = TestContext.Current.CancellationToken;
        var catalog = new PgJ2MeLevelCatalog();
        var loose = new FileSystemAssetSource(original);
        var rows = catalog.Read(loose, token, out var looseIdentity);
        Assert.Equal(identity, looseIdentity);
        Assert.Equal(areaCount, rows.Count);
        Assert.Equal(Enumerable.Range(0, areaCount).Select(area => FormattableString.Invariant($"area_{area:D2}")),
            rows.Select(row => row.MemberSelection));
        Assert.All(rows, row => Assert.Same(loose, row.Member));

        var folder = Directory.CreateTempSubdirectory("nmt-pg-j2me-levels-");
        try
        {
            var outerPath = Path.Combine(folder.FullName, "collection.jar");
            using (var outer = ZipFile.Open(outerPath, ZipArchiveMode.Create))
            {
                using (var manifest = outer.CreateEntry("META-INF/MANIFEST.MF").Open())
                    manifest.Write("Manifest-Version: 1.0\r\n\r\n"u8);
                outer.CreateEntryFromFile(original, "games/park.jar");
            }

            using var archive = ArchiveFileSystem.TryOpen(outerPath);
            Assert.NotNull(archive);
            var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
            Assert.NotNull(backend);
            var nested = new ArchiveAssetSource(backend, Assert.Single(backend.FindAllByName("park.jar")));
            var nestedRows = catalog.Read(nested, token, out var nestedIdentity);
            Assert.Equal(looseIdentity, nestedIdentity);
            Assert.Equal(rows.Select(row => row.MemberSelection), nestedRows.Select(row => row.MemberSelection));
            Assert.All(nestedRows, row => Assert.Same(nested, row.Member));

            var source = PgSceneSource.Read(original, token);
            var nativeView = PgSceneRenderer.Prepare(source, 0, new PgSceneCamera(0, 0), token);
            var expected = PgSceneRenderer.Render(nativeView, token).Composite;
            var camera = new PgSceneCamera(areaCount == 9 ? 4030 : 125250, -500);
            var movedView = PgSceneRenderer.Prepare(source, 0, camera, token);
            var movedPixels = PgSceneRenderer.Render(movedView, token).Composite;
            Assert.False(expected.AsSpan().SequenceEqual(movedPixels));
            // Both positions come from the existing original-renderer oracle. This sample avoids direct triangle edges.
            byte[] expectedSample = areaCount == 9 ? [89, 131, 131, 255] : [230, 220, 237, 255];
            var sampleOffset = (100 * movedView.Profile.Width + 62) * 4;
            Assert.Equal(expectedSample, movedPixels[sampleOffset..(sampleOffset + 4)]);
            foreach (var row in new[] { rows[0], nestedRows[0] })
            {
                Assert.True(row.SupportsNativeCamera);
                var image = row.Render(Level2DLayer.Art, token);
                Assert.NotNull(image);
                Assert.Equal((nativeView.Profile.Width, nativeView.Profile.Height), (image.Value.Width, image.Value.Height));
                Assert.Equal(expected, image.Value.Rgba);
                var moved = row.Render(Level2DLayer.Art, camera, token);
                Assert.NotNull(moved);
                Assert.Equal((image.Value.Width, image.Value.Height), (moved.Value.Width, moved.Value.Height));
                Assert.Equal(movedPixels, moved.Value.Rgba);
            }

            var sceneOutput = Path.Combine(folder.FullName, "scene.png");
            var exported = nestedRows[0].ExportPng(sceneOutput, Level2DLayer.Art, camera, token);
            using (var image = await Image.LoadAsync<Rgba32>(sceneOutput, token))
            {
                Assert.Equal((movedView.Profile.Width, movedView.Profile.Height), exported);
                Assert.Equal(exported, (image.Width, image.Height));
                var pixels = new byte[movedPixels.Length];
                image.CopyPixelDataTo(pixels);
                Assert.Equal(movedPixels, pixels);
            }
            Assert.Throws<InvalidDataException>(() =>
                nestedRows[0].ExportPng(outerPath, Level2DLayer.Art, camera, token));

            var body = PgBodyFile.Read(original, token);
            var looseRider = PgRiderPoseSource.Open(loose, looseIdentity!, token);
            var nestedRider = PgRiderPoseSource.Open(nested, nestedIdentity!, token);
            Assert.Equal(body.Data.ClipOffsets.Count, looseRider.ClipCount);
            Assert.Equal(looseRider.ClipCount, nestedRider.ClipCount);
            Assert.True(looseRider.SupportsPhase(looseRider.DefaultClipId, looseRider.DefaultPhase));
            var plan = PgPoseRenderer.Plan(body, new PgPoseState(0, 32768, true), token: token);
            var expectedPose = PgPoseRenderer.Render(plan, token);
            var loosePose = looseRider.Render(0, 32768, true, token);
            var nestedPose = nestedRider.Render(0, 32768, true, token);
            Assert.Equal((plan.View.Width, plan.View.Height), (nestedPose.Width, nestedPose.Height));
            Assert.Equal(expectedPose, nestedPose.Pixels.ToArray());
            Assert.Equal(loosePose.Pixels.ToArray(), nestedPose.Pixels.ToArray());

            var output = Path.Combine(folder.FullName, "pose.png");
            nestedRider.SavePng(output, nestedPose, token);
            Assert.Equal(PngExporter.Encode(nestedPose, token), File.ReadAllBytes(output));
            Assert.Throws<InvalidDataException>(() => nestedRider.SavePng(outerPath, nestedPose, token));
            Assert.Throws<InvalidDataException>(() => PgRiderPoseSource.Open(nested, new string('0', 64), token));

            var collection = Path.Combine(folder.FullName, "collection.zip");
            File.Copy(outerPath, collection);
            var install = Directory.CreateDirectory(Path.Combine(folder.FullName, "install")).FullName;
            File.Copy(original, Path.Combine(install, "retail.jar"));
            var thumbnail = ImageThumbnailFitter.Fit(looseRider.RenderDefault(token), 96, token);
            var expectedPng = PngExporter.Encode(thumbnail, token);
            await VerifyThumbnailAsync(original, Path.Combine(folder.FullName, "loose"), expectedPng, token);
            await VerifyThumbnailAsync(install, Path.Combine(folder.FullName, "game"), expectedPng, token);
            await VerifyThumbnailAsync(collection, Path.Combine(folder.FullName, "nested"), expectedPng, token);
        }
        finally
        {
            folder.Delete(true);
        }
    }

    private static async Task VerifyThumbnailAsync(string input, string destination, byte[] expected,
        CancellationToken token)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var errors = new StringWriter(CultureInfo.InvariantCulture);
        var command = ActorThumbnailsCommand.Create().Parse([input, "-o", destination]);
        Assert.Empty(command.Errors);
        var code = await command.InvokeAsync(new InvocationConfiguration { Output = output, Error = errors }, token);
        Assert.True(code == 0, errors.ToString());
        var file = Assert.Single(Directory.GetFiles(destination, "*.png"));
        Assert.Equal("rider.png", Path.GetFileName(file));
        Assert.Equal(expected, File.ReadAllBytes(file));
    }
}
