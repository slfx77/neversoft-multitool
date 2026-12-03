// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class Thps4J2MeLevel2DSourceTests(TestPaths paths)
{
    [Fact]
    public void UnrelatedResourcesAndUnverifiedCodeDoNotCreateParkRows()
    {
        var root = Directory.CreateTempSubdirectory("nmt-j2me-gallery-");
        try
        {
            var contents = root.CreateSubdirectory("Contents").FullName;
            var token = TestContext.Current.CancellationToken;
            File.WriteAllBytes(Path.Combine(contents, "alc.png"), [1, 2, 3]);
            Assert.Empty(Thps4J2MeLevel2DSource.ReadFolder(root.FullName, token));
            File.WriteAllBytes(Path.Combine(contents, "THPS4.class"), [0xca, 0xfe, 0xba, 0xbe]);
            File.WriteAllBytes(Path.Combine(contents, "c.class"), [1]);
            Assert.Empty(Thps4J2MeLevel2DSource.ReadFolder(contents, token));
            Assert.Throws<OperationCanceledException>(() =>
                Thps4J2MeLevel2DSource.ReadFolder(contents, new CancellationToken(true)));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [CorpusFact]
    public void InstallAndContentsExposeOnlyTheTwoVerifiedImagesInLevels()
    {
        var token = TestContext.Current.CancellationToken;
        var contents = Thps4J2MeSceneTests.CorpusDirectory(paths);
        var install = Directory.GetParent(contents)!.FullName;
        var expected = Thps4J2MeSceneFile.Read(contents, token);
        foreach (var folder in new[] { install, contents })
        {
            var parks = Thps4J2MeLevel2DSource.ReadFolder(folder, token);
            Assert.Equal(["alc", "cal"], parks.Select(park => park.DisplayName));
            for (var index = 0; index < parks.Count; index++)
            {
                var park = parks[index];
                Assert.Equal(Path.Combine(contents, park.DisplayName + ".png"), park.Member.FileSystemPath);
                Assert.Equal([Level2DLayer.Art], park.Layers);
                var art = park.Render(Level2DLayer.Art);
                Assert.NotNull(art);
                Assert.Equal((176, 208), (art.Value.Width, art.Value.Height));
                Assert.Equal(expected.Render(index, token: token).Composite, art.Value.Rgba);
                Assert.Null(park.Render(Level2DLayer.CollisionHeightfield));
                var thumbnail = park.MakeThumbnail(104, token);
                Assert.Equal((88, 104), (thumbnail.Width, thumbnail.Height));
                var facts = new MeshLevelFacts { FileName = park.DisplayName, IsHandsetLevel = true };
                Assert.True(MeshScanSlicing.Includes(MeshScanSlice.Levels, facts));
                Assert.False(MeshScanSlicing.Includes(MeshScanSlice.Models, facts));
            }
        }
    }

    [CorpusFact]
    public void PackedOriginalMembersKeepDistinctRowsAndExportAfterArchiveRetirement()
    {
        var token = TestContext.Current.CancellationToken;
        var contents = Thps4J2MeSceneTests.CorpusDirectory(paths);
        var root = Directory.CreateTempSubdirectory("nmt-j2me-package-");
        try
        {
            var jar = Path.Combine(root.FullName, "retail-members.jar");
            ZipFile.CreateFromDirectory(contents, jar);
            Assert.True(HandsetLevelArchiveCatalog.HasSceneInputs(jar, token));
            IReadOnlyList<HandsetLevel2DSource> parks;
            using (var fileSystem = ArchiveFileSystem.TryOpen(jar))
            {
                Assert.NotNull(fileSystem);
                var archive = ArchiveAssetBackend.TryBorrowLegacy(fileSystem);
                Assert.NotNull(archive);
                parks = HandsetLevelArchiveCatalog.ReadEarlyLevels(archive, token).ToArray();
                Assert.Equal(["alc.png", "cal.png"], parks.Select(park => park.Member.EntryName));
                Assert.All(parks, park => Assert.Same(archive, Assert.IsType<ArchiveAssetSource>(park.Member).Backend));
            }

            // Reject replacement of the actual package before writing any output.
            Assert.Throws<InvalidDataException>(() => parks[0].ExportPng(jar, Level2DLayer.Art, token));
            var expected = Thps4J2MeSceneFile.Read(contents, token);
            for (var index = 0; index < parks.Count; index++)
            {
                var target = Path.Combine(root.FullName, parks[index].DisplayName + ".png");
                Assert.Equal((176, 208), parks[index].ExportPng(target, Level2DLayer.Art, token));
                var png = StandardImageFile.Parse(File.ReadAllBytes(target));
                Assert.Equal(expected.Render(index, token: token).Composite, Assert.Single(png.Textures).Pixels);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
