using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8CachedSlopeTests(TestPaths paths)
{
    [Theory]
    [InlineData(12, -15, 3, "ccfe09a8583c99a8aee38ead2fff56d98085828815cce285d3ae08d642e8d20b")]
    [InlineData(12, -30, 6, "26c7104e866d44b331ad1b4689550462eef8912d57fdc65b5ca9cf416afa0446")]
    [InlineData(12, 30, 6, "6b3406b00d33c1d1488bbeb1bd1ad8013143cfe782827b840a44aef5316b060d")]
    [InlineData(16, -15, 4, "b0c56fed4aa98e2bfad77dd84757b5e09acbac92b8e881e22ec127ce92e0a688")]
    [InlineData(16, -30, 9, "9e39ed3e8dc3e5d5a7b9b94ccfdfdc9d3acf3731e41f2f77b0edb3d664d8c57a")]
    [InlineData(16, 30, 9, "44505af8d6d70964d544e55606a356a110f3f759a83d0eeee995c41aa481fd9c")]
    [InlineData(22, -15, 5, "7851dadaf621c0e303d45b0652fa07aa6775ef6f000f3bd54ff2211c9a4af1d6")]
    [InlineData(22, -30, 12, "6f777b430e606a1758f4f79a2245fadf76de96e9d150cfff470b7259fec19a45")]
    [InlineData(22, 30, 12, "dd886335732816545ea8aad1bfb7055607c8de1cb468743906e0f31871a27316")]
    [InlineData(44, -15, 11, "3dc8ed304c0494622d4004db9d39c9bce965d5ee06154e3c408626d2fe68d875")]
    [InlineData(44, -30, 25, "e070371e9d4342a156b9108bc590ad9fa922fe539a063aaeb61edd9f3fa94cfc")]
    [InlineData(44, 30, 25, "4307cbe385cb37588d65c62f426e5189e394f737c414812964a7c26355a42847")]
    public void GeneratedTileMatchesIndependentNativeIntegerAndTransparencyReference(int cell, int angle, int height,
        string hash)
    {
        var definition = new P8ObjectType(2, 5, 20, false, 3, 0, angle, 1, 0);
        var tile = P8GeneratedSlopeImage.Create(definition, 90, cell, cell * height);
        Assert.Equal((cell, height, hash), (tile.Width, tile.Height, tile.RgbaSha256));
        Assert.Equal((90, 20), (tile.DefinitionResourceId, tile.DefinitionOffset));
        Assert.Throws<InvalidDataException>(() =>
            P8GeneratedSlopeImage.Create(definition, 90, cell, cell * height - 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    public void DegenerateSlopeRejectsBeforeAllocatingAnEmptyTile(int angle)
    {
        Assert.Throws<InvalidDataException>(() =>
            P8GeneratedSlopeImage.Create(new P8ObjectType(2, 0, 20, false, 3, 0, angle, 1, 0), 90, 16, 4096));
    }

    [Fact]
    public void NativeTileClipFillHeightAndRestoredResidualClipRemainDistinct()
    {
        WithJar((input, _, _) =>
        {
            var file = P8SceneFile.Read(input);
            Assert.Equal(16, file.CachedSlopeCellSize);
            Assert.True(file.Images.Single(image => image.Slot == 2).Missing);
            Assert.Single(file.GeneratedSlopeImages);
            var render = P8SceneRenderer.Render(file, file.Levels[0], new P8SceneView(96, 62, 65, 36));

            byte Alpha(int x, int y)
            {
                return render.Layers[2][((y - 62) * 65 + x - 96) * 4 + 3];
            }

            Assert.Equal(255, Alpha(112, 95)); // Per-tile color fill.
            Assert.Equal(0, Alpha(112, 96)); // Native fill excludes original bottom; no invented +1.
            Assert.Equal(0, Alpha(111, 97)); // Opaque source-tile row lies outside the terrain clip.
            Assert.Equal(255, Alpha(160, 96)); // Residual rectangle uses the restored canvas clip.
            Assert.Equal(0, Alpha(160, 97));
        });
    }

    [Fact]
    public void PopulatedAuthoredImageIsPreservedInsteadOfGeneratingAReplacement()
    {
        WithJar((_, directory, canvas) =>
        {
            var resources = ReducedFixture();
            resources[91] = P8SceneFileTests.Fixture()[99];
            var input = Path.Combine(directory, "authored.jar");
            P8SceneFileTests.WriteJar(input, resources, canvasBytes: canvas);
            var file = P8SceneFile.Read(input);
            Assert.Empty(file.GeneratedSlopeImages);
            Assert.Equal(2, file.Images.Single(image => image.Slot == 2).Width);
            P8SceneRenderer.Preflight(file, file.Levels[0], new P8SceneView(96, 62, 65, 36));
        });
    }

    [Fact]
    public void GeneratedImageAliasIsCheckedBeforeEncodedImagesOrManifestsAreWritten()
    {
        WithJar((input, directory, _) =>
        {
            var control = Path.Combine(directory, "control");
            Assert.Equal(0, P8SceneCommand.Execute(input, control, 0, 96, 62, 65, 36));
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(control, "level_00", "scene.json")));
            Assert.Equal(16, json.RootElement.GetProperty("cachedSlopeCellSize").GetInt32());
            var generated = Assert.Single(json.RootElement.GetProperty("generatedSlopeImages").EnumerateArray());
            Assert.Equal(90, generated.GetProperty("definitionResourceId").GetInt32());
            Assert.True(json.RootElement.GetProperty("images").EnumerateArray()
                .Single(image => image.GetProperty("slot").GetInt32() == 2).GetProperty("missing").GetBoolean());
            Assert.DoesNotContain(generated.EnumerateObject(), static property => property.NameEquals("pixels"));
            var output = Path.Combine(directory, "blocked");
            var target = Path.Combine(output, generated.GetProperty("fileName").GetString()!);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(input, target);
            var sourceBytes = File.ReadAllBytes(input);
            Assert.Equal(1, P8SceneCommand.Execute(input, output, 0));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(sourceBytes, File.ReadAllBytes(input));
            Assert.Equal(sourceBytes, File.ReadAllBytes(target));
        });
    }

    private void WithJar([JetBrains.Annotations.InstantHandle] Action<string, string, byte[]> action)
    {
        var reference = MobileCorpus.Package(paths.SampleBuildsDir, "7e214ec584f9ece456fab7b3cc3ee5368ca13f0b902400f8ed74accdc544484c",
            Path.Combine("Tony Hawk's Project 8 (J2ME - Variants)", "Variants", "7e214ec584f9ece456fab7b3cc3ee5368ca13f0b902400f8ed74accdc544484c"));
        Assert.SkipWhen(!File.Exists(reference), "Mobile corpus unavailable.");
        using var jar = ZipFile.OpenRead(reference);
        using var stream = jar.GetEntry("a.class")!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var canvas = buffer.ToArray();
        var directory = Path.Combine(Path.GetTempPath(), "p8-cached-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "original.jar");
            P8SceneFileTests.WriteJar(input, ReducedFixture(), canvasBytes: canvas);
            var file = P8SceneFile.Read(input);
            Assert.Equal(5, file.Levels.Count);
            P8SceneRenderer.Preflight(file, file.Levels[0], new P8SceneView(96, 62, 65, 36));
            action(input, directory, canvas);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    internal static Dictionary<int, byte[]> ReducedFixture()
    {
        var original = P8SceneFileTests.Fixture();
        var resources = Enumerable.Range(76, 5).ToDictionary(id => id, id => original[id]);
        resources[73] = original[73];
        resources[74] = original[74];
        for (var level = 0; level < 5; level++)
        {
            resources[81 + level] = original[86];
        }

        resources[86] = Ints(Enumerable.Range(0, 25).Select(index => index % 5 == 2 ? 81 + index / 5 : -1).ToArray());
        resources[87] = original[92];
        resources[88] = original[93];
        resources[89] = original[94];
        resources[90] = [.. original[95], 6];
        resources[90][20] = 3;
        resources[91] = [];
        resources[92] = original[104];
        resources[93] = original[99];
        resources[94] = original[104];
        resources[99] = Ints(-1, 93, 91, -1, -1, -1, -1, -1, -1, -1);
        resources[100] = Ints(-1, 94, 92, -1, -1, -1, -1, -1, -1, -1);
        resources[101] = original[108];
        resources[102] = original[109];
        return resources;
    }

    private static byte[] Ints(params int[] values)
    {
        var result = new byte[values.Length * 4];
        for (var i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(result.AsSpan(i * 4), values[i]);
        }

        return result;
    }
}
