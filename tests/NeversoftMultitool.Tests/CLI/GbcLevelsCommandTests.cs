using NeversoftMultitool.Tests.Helpers;
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Rendering.Level2d;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcLevelsCommandTests(TestPaths paths)
{
    [Fact]
    public void ExportsEveryInitialBackgroundAndNativeSourceWithIndependentGoldenHashes()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, GbcLevelsCommand.Execute(input, output));
            Assert.Equal(228, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            using var manifest =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-levels-manifest.json")));
            using var golden =
                JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3Levels.json")));
            var record = manifest.RootElement;
            Assert.Equal(GbcThps3LevelCatalog.SupportedSha256, record.GetProperty("sourceSha256").GetString());
            Assert.Equal(9, record.GetProperty("levels").GetArrayLength());
            Assert.Equal(18, record.GetProperty("rasters").GetArrayLength());
            Assert.Equal(227, record.GetProperty("artifacts").GetArrayLength());
            Assert.Contains("initial", record.GetProperty("scope").GetString());
            Assert.Contains("not a collision simulation", record.GetProperty("collisionPolicy").GetString());
            foreach (var artifact in record.GetProperty("artifacts").EnumerateArray())
            {
                var bytes = File.ReadAllBytes(Path.Combine(output, artifact.GetProperty("path").GetString()!));
                Assert.Equal(artifact.GetProperty("bytes").GetInt32(), bytes.Length);
                Assert.Equal(artifact.GetProperty("sha256").GetString(), Hash(bytes));
            }

            foreach (var raster in record.GetProperty("rasters").EnumerateArray())
            {
                var expected = golden.RootElement.GetProperty("levels")[raster.GetProperty("levelIndex").GetInt32()];
                var collision = raster.GetProperty("kind").GetString() == "nativeCollisionDiagnostic";
                var relative = raster.GetProperty("path").GetString()!;
                Assert.EndsWith(collision ? "collision-diagnostic.png" : "background.png", relative);
                var bytes = File.ReadAllBytes(Path.Combine(output, relative));
                using var image = Image.Load<Rgba32>(bytes);
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(
                    expected.GetProperty(collision ? "diagnosticRgbaSha256" : "backgroundRgbaSha256").GetString(),
                    Hash(rgba));
                Assert.Equal(raster.GetProperty("rgbaSha256").GetString(), Hash(rgba));
                Assert.Equal(raster.GetProperty("pngSha256").GetString(), Hash(bytes));
                Assert.Equal(expected.GetProperty("pixelWidth").GetInt32(), image.Width);
                Assert.Equal(expected.GetProperty("pixelHeight").GetInt32(), image.Height);
            }

            foreach (var level in record.GetProperty("levels").EnumerateArray())
            {
                var index = level.GetProperty("index").GetInt32();
                var expected = golden.RootElement.GetProperty("levels")[index];
                var folder = Path.Combine(output, $"level_{index:D2}");
                Assert.Equal(expected.GetProperty("visualMapSha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(folder, "visual-map-u16le.bin"))));
                Assert.Equal(expected.GetProperty("collisionMapSha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(folder, "collision-map-u8.bin"))));
                Assert.Equal(expected.GetProperty("visualDictionary").GetProperty("sha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(folder, "visual-dictionary-prefix.bin"))));
                Assert.Equal(expected.GetProperty("collisionDictionary").GetProperty("sha256").GetString(),
                    Hash(File.ReadAllBytes(Path.Combine(folder, "collision-dictionary-prefix.bin"))));
                Assert.Equal(expected.GetProperty("descriptorHex").GetString(),
                    Convert.ToHexStringLower(File.ReadAllBytes(Path.Combine(folder, "descriptor.bin"))));
                var setup = level.GetProperty("setup");
                Assert.Equal(
                    original.AsSpan(setup.GetProperty("romOffset").GetInt32(), setup.GetProperty("bytes").GetInt32())
                        .ToArray(),
                    File.ReadAllBytes(Path.Combine(folder, "setup.bin")));
                foreach (var stream in level.GetProperty("streams").EnumerateArray())
                {
                    var slot = stream.GetProperty("slot").GetInt32();
                    var reference = expected.GetProperty("streams")[slot];
                    Assert.Equal(reference.GetProperty("sha256").GetString(),
                        Hash(File.ReadAllBytes(Path.Combine(folder, $"stream_{slot}.stored.bin"))));
                    Assert.Equal(reference.GetProperty("decodedSha256").GetString(),
                        Hash(File.ReadAllBytes(Path.Combine(folder, $"stream_{slot}.decoded.bin"))));
                }
            }

            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void SelectedCanadaTileStateWritesOnlyItsExactPng()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "state");
            Assert.Equal(0, GbcLevelsCommand.Create().Parse([input, "-o", output, "--level", "2", "--tile-state", "1"]).Invoke());
            var file = Assert.Single(Directory.GetFileSystemEntries(output));
            Assert.Equal("level_02_tiles_01.png", Path.GetFileName(file));
            var token = TestContext.Current.CancellationToken;
            var expected = GbcThps3LevelCatalog.Load(original, token).RenderBackgroundTileState(2, 1, token);
            using var image = Image.Load<Rgba32>(file);
            Assert.Equal(expected.Width, image.Width);
            Assert.Equal(expected.Height, image.Height);
            var rgba = new byte[expected.Pixels.Length];
            image.CopyPixelDataTo(rgba);
            Assert.True(expected.Pixels.Span.SequenceEqual(rgba));
        });
    }

    [Theory]
    [InlineData("Tony Hawk's Pro Skater (2000-3, GBC - Final)", 0, null, false)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)", 0, null, false)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)", 2, null, false)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)", 2, 20, false)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)", 2, 20, true)]
    public void SelectedLevelWritesOnePngMatchingTheLevelsViewer(string sample, int index, int? mapCopy,
        bool collisionDiagnostic)
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "selected");
            var arguments = new List<string> { input, "-o", output, "--level", index.ToString(CultureInfo.InvariantCulture) };
            var token = TestContext.Current.CancellationToken;
            var selection = GbcLevel2DSource.LoadLevels(original, token)[index];
            var name = FormattableString.Invariant($"level_{index:D2}");
            if (mapCopy is { } copy)
            {
                arguments.AddRange(["--map-copy", copy.ToString(CultureInfo.InvariantCulture)]);
                selection = Assert.Single(selection.MapCopyStates, state => state.MapCopyContext == copy);
                name += FormattableString.Invariant($"_copy_{copy:D2}");
            }

            if (collisionDiagnostic)
            {
                arguments.Add("--collision-diagnostic");
                name += "_collision-diagnostic";
            }

            Assert.Equal(0, GbcLevelsCommand.Create().Parse(arguments.ToArray()).Invoke());
            var file = Assert.Single(Directory.GetFileSystemEntries(output));
            Assert.Equal(name + ".png", Path.GetFileName(file));
            var layer = collisionDiagnostic ? Level2DLayer.CollisionDiagnostic : Level2DLayer.Art;
            var expected = Assert.IsType<Level2DRender>(selection.Render(layer, token));
            using var image = Image.Load<Rgba32>(file);
            Assert.Equal((expected.Width, expected.Height), (image.Width, image.Height));
            var rgba = new byte[expected.Rgba.Length];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(expected.Rgba, rgba);
        }, sample);
    }

    [Fact]
    public void ZippedCartridgeWritesTheSameSelectedMapCopyAsLooseCartridge()
    {
        WithSource((root, input, _) =>
        {
            var zipPath = Path.Combine(root, "source.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(input, "cartridge/game.GBC", CompressionLevel.Fastest);
            }

            var looseOutput = Path.Combine(root, "loose");
            var zipOutput = Path.Combine(root, "zipped");
            var command = GbcLevelsCommand.Create();
            Assert.Equal(0, command.Parse([input, "-o", looseOutput, "--level", "2", "--map-copy", "20"]).Invoke());
            Assert.Equal(0, command.Parse([zipPath, "-o", zipOutput, "--level", "2", "--map-copy", "20"]).Invoke());
            var loose = Assert.Single(Directory.GetFiles(looseOutput));
            var zipped = Assert.Single(Directory.GetFiles(zipOutput));
            Assert.Equal(Path.GetFileName(loose), Path.GetFileName(zipped));
            Assert.Equal(File.ReadAllBytes(loose), File.ReadAllBytes(zipped));
        });
    }

    [Fact]
    public void ZipWithTwoCartridgesIsRejectedBeforeCreatingOutput()
    {
        WithSource((root, input, _) =>
        {
            var zipPath = Path.Combine(root, "collection.zip");
            using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                zip.CreateEntryFromFile(input, "one.gbc", CompressionLevel.Fastest);
                zip.CreateEntryFromFile(input, "two.gbc", CompressionLevel.Fastest);
            }

            var output = Path.Combine(root, "export");
            Assert.Equal(1, GbcLevelsCommand.Create().Parse([zipPath, "-o", output, "--level", "2"]).Invoke());
            Assert.False(Directory.Exists(output));
        });
    }

    [Theory]
    [InlineData("Tony Hawk's Pro Skater (2000-3, GBC - Final)")]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)")]
    public void CollisionDiagnosticSelectionExportsOnlyTheRequestedLayer(string sample)
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "diagnostic");
            var command = GbcLevelsCommand.Create();
            // The destination is new. Adjacent paths are protected without opening their contents.
            using var unrelated = new FileStream(Path.Combine(root, "unrelated.bin"), FileMode.CreateNew,
                FileAccess.Write, FileShare.None);
            Assert.Equal(0, command.Parse([input, "-o", output, "--level", "0", "--collision-diagnostic"]).Invoke());
            var file = Assert.Single(Directory.GetFileSystemEntries(output));
            Assert.Equal("level_00_collision-diagnostic.png", Path.GetFileName(file));
            var token = TestContext.Current.CancellationToken;
            var expected = GbcLevel2DSource.LoadLevels(original, token)[0].Render(Level2DLayer.CollisionDiagnostic, token);
            Assert.NotNull(expected);
            using var image = Image.Load<Rgba32>(file);
            Assert.Equal((expected.Value.Width, expected.Value.Height), (image.Width, image.Height));
            var rgba = new byte[expected.Value.Rgba.Length];
            image.CopyPixelDataTo(rgba);
            Assert.Equal(expected.Value.Rgba, rgba);
            Assert.Equal(original, File.ReadAllBytes(input));
        }, sample);
    }

    [Fact]
    public void Thps2TerrainDiagnosticsMatchAllOriginalGridWords()
    {
        WithSource((root, input, original) =>
        {
            const Level2DLayer layer = Level2DLayer.CollisionDiagnostic;
            using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps2TerrainGrid.json")));
            var token = TestContext.Current.CancellationToken;
            var levels = GbcLevel2DSource.LoadLevels(original, token);
            foreach (var grid in golden.RootElement.GetProperty("levels").EnumerateArray())
            {
                var index = grid.GetProperty("globalLevel").GetInt32();
                Assert.Contains(layer, levels[index].Layers);
                var output = Path.Combine(root, FormattableString.Invariant($"grid-{index}"));
                Assert.Equal(0, GbcLevelsCommand.Create().Parse([input, "-o", output, "--level",
                    index.ToString(CultureInfo.InvariantCulture), "--collision-diagnostic"]).Invoke());
                var path = Assert.Single(Directory.GetFileSystemEntries(output));
                Assert.Equal(FormattableString.Invariant($"level_{index:D2}_collision-diagnostic.png"), Path.GetFileName(path));
                using var image = Image.Load<Rgba32>(path);
                Assert.Equal((512, 32), (image.Width, image.Height));

                var preview = Assert.IsType<Level2DRender>(levels[index].Render(layer, token));
                Assert.Equal((image.Width, image.Height), (preview.Width, preview.Height));
                var rgba = new byte[image.Width * image.Height * 4];
                image.CopyPixelDataTo(rgba);
                Assert.Equal(preview.Rgba, rgba);
                var words = new byte[image.Width * image.Height * 2];
                for (var pixel = 0; pixel < rgba.Length; pixel += 4)
                {
                    words[pixel / 2] = unchecked((byte)((rgba[pixel] - 38) * 87));
                    words[pixel / 2 + 1] = unchecked((byte)((rgba[pixel + 1] - 42) * 189));
                }
                Assert.Equal(Convert.FromHexString(grid.GetProperty("originalQueryWordsHex").GetString()!), words);
            }
            Assert.Equal(original, File.ReadAllBytes(input));
        }, "Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
    }

    [Fact]
    public void Thps2HeightProfileDiagnosticsMatchEveryOriginalHeightWord()
    {
        WithSource((root, input, original) =>
        {
            using var golden = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!,
                "GbcThps2HeightProfiles.json")));
            var levels = GbcLevel2DSource.LoadLevels(original, TestContext.Current.CancellationToken);
            foreach (var profile in golden.RootElement.GetProperty("levels").EnumerateArray())
            {
                var index = profile.GetProperty("globalLevel").GetInt32();
                Assert.Contains(Level2DLayer.CollisionDiagnostic, levels[index].Layers);
                var bytes = Convert.FromHexString(profile.GetProperty("profile").GetProperty("sourceHex").GetString()!);
                var expected = Enumerable.Range(0, bytes.Length / sizeof(ushort))
                    .Select(x => (int)BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(x * sizeof(ushort), sizeof(ushort))))
                    .ToArray();
                var output = Path.Combine(root, FormattableString.Invariant($"profile-{index}"));
                Assert.Equal(0, GbcLevelsCommand.Create().Parse([input, "-o", output, "--level",
                    index.ToString(CultureInfo.InvariantCulture), "--collision-diagnostic"]).Invoke());
                var path = Assert.Single(Directory.GetFileSystemEntries(output));
                Assert.Equal(FormattableString.Invariant($"level_{index:D2}_collision-diagnostic.png"), Path.GetFileName(path));
                using var image = Image.Load<Rgba32>(path);
                Assert.Equal((expected.Length, expected.Max() + 1), (image.Width, image.Height));

                var actual = new int[image.Width];
                Array.Fill(actual, -1);
                var markers = 0;
                image.ProcessPixelRows(pixels =>
                {
                    for (var y = 0; y < pixels.Height; y++)
                    {
                        var row = pixels.GetRowSpan(y);
                        for (var x = 0; x < row.Length; x++)
                        {
                            if (row[x].A != 0)
                            {
                                Assert.Equal(byte.MaxValue, row[x].A);
                                actual[x] = y;
                                markers++;
                            }
                        }
                    }
                });
                Assert.Equal(expected.Length, markers);
                Assert.Equal(expected, actual);
            }
            Assert.Equal(original, File.ReadAllBytes(input));
        }, "Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
    }

    [Fact]
    public void IncompleteOrOutOfRangeSelectionWritesNothingAndAdjacentSourcesAreProtected()
    {
        WithSource((root, input, _) =>
        {
            var output = Path.Combine(root, "state");
            var command = GbcLevelsCommand.Create();
            Assert.Equal(1, command.Parse([input, "-o", output, "--level", "999"]).Invoke());
            Assert.Equal(1, command.Parse([input, "-o", output, "--tile-state", "1"]).Invoke());
            Assert.Equal(1, command.Parse([input, "-o", output, "--map-copy", "0"]).Invoke());
            Assert.Equal(1, command.Parse([input, "-o", output, "--level", "2", "--map-copy", "0"]).Invoke());
            Assert.Equal(1, command.Parse([input, "-o", output, "--level", "2", "--map-copy", "20",
                "--tile-state", "1"]).Invoke());
            Assert.Equal(1, command.Parse([input, "-o", output, "--collision-diagnostic"]).Invoke());
            Assert.Equal(1, command.Parse([input, "-o", output, "--level", "2", "--tile-state", "1",
                "--collision-diagnostic"]).Invoke());
            Assert.Equal(1, command.Parse([input, "-o", output, "--level", "2", "--tile-state", "999"]).Invoke());
            Assert.False(Directory.Exists(output));

            var adjacent = Path.Combine(root, "level_02_tiles_01.png");
            File.WriteAllBytes(adjacent, [2, 1]);
            Assert.Equal(1, command.Parse([input, "-o", root, "--level", "2", "--tile-state", "1"]).Invoke());
            Assert.Equal(new byte[] { 2, 1 }, File.ReadAllBytes(adjacent));
        });
    }

    [Theory]
    [InlineData("Tony Hawk's Pro Skater (2000-3, GBC - Final)")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)")]
    public void EarlierTitlesDeclineExplicitThps3TileStates(string sample)
    {
        WithSource((root, input, _) =>
        {
            var output = Path.Combine(root, "state");
            Assert.Equal(1, GbcLevelsCommand.Create().Parse([input, "-o", output, "--level", "0", "--tile-state", "0"]).Invoke());
            Assert.False(Directory.Exists(output));
        }, sample);
    }

    [Fact]
    public void LastDestinationConflictPreventsAllEarlierPublication()
    {
        WithSource((root, input, original) =>
        {
            var output = Path.Combine(root, "export");
            Directory.CreateDirectory(Path.Combine(output, "gbc-levels-manifest.json"));
            Assert.Equal(1, GbcLevelsCommand.Execute(input, output));
            Assert.Empty(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void AdjacentOriginalAtManifestPathIsProtectedBeforePublication()
    {
        WithSource((root, input, original) =>
        {
            var adjacent = Path.Combine(root, "gbc-levels-manifest.json");
            File.WriteAllBytes(adjacent, [2, 7, 1, 8]);
            Assert.Equal(1, GbcLevelsCommand.Execute(input, root));
            Assert.Equal(new byte[] { 2, 7, 1, 8 }, File.ReadAllBytes(adjacent));
            Assert.Equal(original, File.ReadAllBytes(input));
            Assert.Equal(2, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        });
    }

    [Fact]
    public void UnknownCartridgeCreatesNoExport()
    {
        WithSource((root, input, original) =>
        {
            original[^1] ^= 1;
            File.WriteAllBytes(input, original);
            var output = Path.Combine(root, "export");
            Assert.Equal(1, GbcLevelsCommand.Execute(input, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [Fact]
    public void CancellationPrecedesInputAccess()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            GbcLevelsCommand.Execute("absent.gbc", null, cancellation.Token));
    }

    private void WithSource([JetBrains.Annotations.InstantHandle] Action<string, string, byte[]> action,
        string sample = "Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)")
    {
        var source = paths.FindGbcRom(sample);
        Assert.SkipWhen(source == null, $"{sample} cartridge not available");
        var original = File.ReadAllBytes(source);
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-levels-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            File.WriteAllBytes(input, original);
            action(root, input, original);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-levels-test-");
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
