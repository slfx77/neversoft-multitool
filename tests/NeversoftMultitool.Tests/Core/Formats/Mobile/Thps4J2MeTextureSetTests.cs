// SPDX-License-Identifier: 0BSD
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

    [Fact]
    public void OtherGamesCanUseBoxNamesWithoutBecomingHandsetSpriteRows()
    {
        Assert.True(Thps4J2MeSpriteFile.IsSpriteTable("ss5r.box"));
        Assert.False(Thps4J2MeSpriteFile.IsSpriteTable("ss5r.png"));
        Assert.False(Thps4J2MeSpriteFile.IsSpriteTable("menu.box"));
        var unrelated = new BufferedAssetSource("another game", "tr.box", [1, 0, 0, 5, 5]);
        Assert.Empty(Thps4J2MeTextureSet.Read(unrelated));
    }
}
