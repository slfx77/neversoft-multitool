// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class Thps4J2MeTextureSetTests(TestPaths paths)
{
    [CorpusFact]
    public void GalleryAndExporterReadTheSelectedHandsetTableAndKeepItsSpriteNumbers()
    {
        var token = TestContext.Current.CancellationToken;
        var contents = Thps4J2MeSceneTests.CorpusDirectory(paths);
        var root = Directory.CreateTempSubdirectory("nmt-handset-gallery-");
        try
        {
            var jar = MobileCorpus.PackageIn(Path.GetDirectoryName(contents)!);
            using var archive = ArchiveFileSystem.TryOpen(jar);
            Assert.NotNull(archive);
            var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
            Assert.NotNull(backend);
            var boxes = backend.Entries.Where(entry => Thps4J2MeSpriteFile.IsSpriteTable(entry.Name)).ToArray();
            Assert.Equal(14, boxes.Length);
            var count = 0;
            foreach (var box in boxes)
            {
                var source = new ArchiveAssetSource(backend, box);
                var sprites = Thps4J2MeTextureSet.Read(source, token);
                count += sprites.Count;
                Assert.Equal(sprites.Count, TextureSourceDecoding.CountTextures(source, TextureFileFormat.Thps4J2MeSprites, token));
                Assert.All(sprites, sprite => Assert.Equal(sprite.Width * sprite.Height * 4, sprite.Pixels.Length));
            }
            Assert.Equal(287, count);

            var selected = Assert.Single(boxes, entry => entry.Name == "tr.box");
            var sheet = new ArchiveAssetSource(backend, selected);
            var request = new TextureExtractionRequest(sheet, selected.Name, "game.jar::tr.box",
                TextureFileFormat.Thps4J2MeSprites, root.FullName, true, false, false);
            var result = TextureExtractionOperations.Execute(request, token);
            Assert.True(result.Success);
            Assert.Equal(Thps4J2MeTextureSet.Read(sheet, token).Count, result.TexturesWritten);
            var directory = StandardImagePaths.GetBankDirectory(root.FullName, request.RelativePath, true);
            var image = Assert.Single(StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(directory, "sprite_007.png"))).Textures);
            var expected = Thps4J2MeSpriteFile.Read(new FileSystemAssetSource(Path.Combine(contents, "tr.box"))).Sprites[7];
            Assert.Equal((expected.Width, expected.Height), (image.Width, image.Height));
            Assert.Equal(expected.Pixels, image.Pixels);
            Assert.True(TextureExtractionOperations.Execute(request, token).Skipped);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [CorpusFact]
    public void ImageCommandExportsOriginalPngsAndCroppedSpritesFromTheSameJar()
    {
        var token = TestContext.Current.CancellationToken;
        var contents = Thps4J2MeSceneTests.CorpusDirectory(paths);
        var jar = MobileCorpus.PackageIn(Path.GetDirectoryName(contents)!);
        var root = Directory.CreateTempSubdirectory("nmt-handset-images-");
        try
        {
            Assert.Equal(0, ImageCommand.Execute(jar, root.FullName, false, token));
            var output = Path.Combine(root.FullName, Path.GetFileName(jar));
            Assert.Equal(27, Directory.EnumerateFiles(output, "*.png").Count());
            Assert.Equal(314, Directory.EnumerateFiles(output, "*.png", SearchOption.AllDirectories).Count());

            var expectedBackground = ReadPng(Path.Combine(contents, "alc.png"));
            var background = ReadPng(Path.Combine(output, "alc.png"));
            Assert.Equal((176, 208), (background.Width, background.Height));
            Assert.Equal(expectedBackground.Pixels, background.Pixels);

            var expectedSprite = Thps4J2MeSpriteFile.Read(new FileSystemAssetSource(Path.Combine(contents, "tr.box")))
                .Sprites[7];
            var sprite = ReadPng(Path.Combine(output, "tr.box_images", "sprite_007.png"));
            Assert.Equal((expectedSprite.Width, expectedSprite.Height), (sprite.Width, sprite.Height));
            Assert.Equal(expectedSprite.Pixels, sprite.Pixels);
        }
        finally
        {
            root.Delete(true);
        }

        static Ps2Texture ReadPng(string path) => Assert.Single(StandardImageFile.Parse(File.ReadAllBytes(path)).Textures);
    }

    [Fact]
    public void OtherGamesCanUseBoxNamesWithoutBecomingHandsetSpriteRows()
    {
        Assert.True(Thps4J2MeSpriteFile.IsSpriteTable("ss5r.box"));
        Assert.False(Thps4J2MeSpriteFile.IsSpriteTable("ss5r.png"));
        Assert.False(Thps4J2MeSpriteFile.IsSpriteTable("menu.box"));
        var unrelated = new BufferedAssetSource("another game", "tr.box", [1, 0, 0, 5, 5]);
        Assert.Empty(Thps4J2MeTextureSet.Read(unrelated));
        Assert.Empty(Thps4J2MeTextureSet.Open(unrelated).Sequences);
    }

    [CorpusFact]
    public void SequencePreviewAndExportsKeepRepeatedAndTransparentStepsAtTheirOriginalOffsets()
    {
        var token = TestContext.Current.CancellationToken;
        var contents = Thps4J2MeSceneTests.CorpusDirectory(paths);
        var jar = MobileCorpus.PackageIn(Path.GetDirectoryName(contents)!);
        using var archive = ArchiveFileSystem.TryOpen(jar);
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var tables = backend.Entries.Where(e => Thps4J2MeSpriteFile.IsSpriteTable(e.Name))
            .ToDictionary(e => e.Name, e => Thps4J2MeTextureSet.Open(new ArchiveAssetSource(backend, e), token));
        Assert.Equal(80, tables.Values.Sum(sheet => sheet.Sequences.Count));
        Assert.Equal(750, tables.Values.SelectMany(sheet => sheet.Sequences).Sum(sequence => sequence.Frames.Count));

        var right = tables["tr.box"];
        Assert.Equal(new[] { 7, 7, 8, 9, 9, 10, 11, 11, 12, 13 }, right.Sequences[1].Frames);
        var first = right.RenderStep(1, 0);
        Assert.Equal((22, 27), (first.Width, first.Height));
        Assert.Equal(first.Pixels.ToArray(), right.RenderStep(1, 1).Pixels.ToArray());
        Assert.False(first.Pixels.Span.SequenceEqual(right.RenderStep(1, 2).Pixels.Span));

        var grab = Thps4J2MeTextureSet.Open(new FileSystemAssetSource(Path.Combine(contents, "ss5r.box")), token);
        var posed = grab.RenderStep(0, 0);
        Assert.Equal((38, 27), (posed.Width, posed.Height));
        Assert.Equal(new byte[] { 0, 24, 112, 255 }, posed.Pixels.Slice((8 * posed.Width + 6) * 4, 4).ToArray());
        var root = Directory.CreateTempSubdirectory("nmt-handset-step-");
        try
        {
            CheckExport(right, 1, 1, first.Pixels.ToArray(), 22, 27);
            CheckExport(grab, 0, 10, new byte[38 * 27 * 4], 38, 27);
            CheckSequenceExport(right, 1);
            CheckSequenceExport(grab, 0);
        }
        finally { root.Delete(true); }

        void CheckExport(Thps4J2MeTextureSet sheet, int sequence, int step, byte[] expected, int width, int height)
        {
            var target = Path.Combine(root.FullName, sheet.Stem + ".png");
            sheet.ExportStep(target, sequence, step, token);
            var saved = Assert.Single(StandardImageFile.Parse(File.ReadAllBytes(target)).Textures);
            Assert.Equal((width, height), (saved.Width, saved.Height));
            Assert.Equal(expected, saved.Pixels);
        }

        void CheckSequenceExport(Thps4J2MeTextureSet sheet, int sequence)
        {
            var target = Path.Combine(root.FullName, sheet.Stem + ".zip");
            sheet.ExportSequence(target, sequence, token);
            using var zip = ZipFile.OpenRead(target);
            Assert.Equal(sheet.Sequences[sequence].Frames.Count, zip.Entries.Count);
            for (var step = 0; step < zip.Entries.Count; step++)
            {
                var entry = zip.Entries[step];
                Assert.Equal(FormattableString.Invariant($"step_{step:D3}.png"), entry.FullName);
                using var input = entry.Open();
                using var bytes = new MemoryStream();
                input.CopyTo(bytes);
                var saved = Assert.Single(StandardImageFile.Parse(bytes.ToArray()).Textures);
                var expected = sheet.RenderStep(sequence, step);
                Assert.Equal((expected.Width, expected.Height), (saved.Width, saved.Height));
                Assert.Equal(expected.Pixels.ToArray(), saved.Pixels);
            }
        }
    }
}
