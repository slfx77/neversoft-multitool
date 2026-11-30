// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mobile;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8BorrowedSceneTests
{
    [Fact]
    public void NestedOriginalRemainsReadableAndItsOverviewMatchesTheStandaloneCli()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-p8-borrowed-");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var gamePath = Path.Combine(directory.FullName, "game.jar");
            P8SceneFileTests.WriteJar(gamePath, P8SceneFileTests.Fixture());
            var bundlePath = Path.Combine(directory.FullName, "collection.jar");
            using (var bundle = ZipFile.Open(bundlePath, ZipArchiveMode.Create))
            {
                using (var manifest = bundle.CreateEntry("META-INF/MANIFEST.MF").Open())
                {
                    manifest.Write("Manifest-Version: 1.0\r\n"u8);
                }
                bundle.CreateEntryFromFile(gamePath, "games/game.jar");
            }

            P8SceneFile scene;
            using (var outer = ArchiveFileSystem.TryOpen(bundlePath))
            {
                Assert.NotNull(outer);
                var member = Assert.Single(outer.FindAllByName("game.jar"));
                using var jar = outer.TryOpenNested(member, token);
                Assert.NotNull(jar);
                Assert.Same(outer, jar.Parent);
                Assert.Equal(outer.ContainerPath, jar.ContainerPath);
                var canvas = Assert.Single(jar.FindAllByName("a.class"));
                var before = jar.ReadEntry(canvas);
                scene = P8SceneFile.Read(jar, token);
                Assert.Equal(before, jar.ReadEntry(canvas));
            }

            var level = scene.Levels[0];
            var view = P8SceneRenderer.Overview(P8SceneRenderer.GetBounds(scene, level));
            var result = P8SceneRenderer.Render(scene, level, view);
            var output = Path.Combine(directory.FullName, "cli");
            Assert.Equal(0, P8SceneCommand.Execute(gamePath, output, level: 0, token: token));
            using var png = Image.Load<Rgba32>(Path.Combine(output, "level_00", "scene.png"));
            Assert.Equal((view.Width, view.Height), (png.Width, png.Height));
            var pixels = new byte[view.Width * view.Height * 4];
            png.CopyPixelDataTo(pixels);
            Assert.Equal(pixels, result.Composite);
        }
        finally
        {
            directory.Delete(true);
        }
    }
}
