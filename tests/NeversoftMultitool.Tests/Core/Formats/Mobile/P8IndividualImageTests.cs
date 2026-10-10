using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8IndividualImageTests(TestPaths paths)
{
    [Fact]
    public void NegativeReferencesEmptyResourcesAndPositiveImagesRetainDistinctProvenance()
    {
        WithFixture((input, directory, resources, _) =>
        {
            var file = P8SceneFile.Read(input);
            Assert.Equal((96, 65, 24000, 12),
                (file.ViewportWidth, file.ViewportHeight, file.Projection, file.CachedSlopeCellSize));
            var images = file.Images.Where(image => image.Slot == 2).ToArray();
            Assert.Equal(3, images.Length);
            Assert.True(images[0].Missing);
            Assert.Equal(91, images[0].ResourceId);
            Assert.True(images[1].Missing);
            Assert.Equal(-1, images[1].ResourceId);
            Assert.False(images[2].Missing);
            Assert.Equal(93, images[2].ResourceId);
            Assert.Equal(0, images[2].Offset);
            Assert.Equal((12, 6),
                (Assert.Single(file.GeneratedSlopeImages).Width, file.GeneratedSlopeImages[0].Height));
            var output = Path.Combine(directory, "output");
            Assert.Equal(0, P8SceneCommand.Execute(input, output, 0));
            using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "level_00", "scene.json")));
            Assert.Equal(7, manifest.RootElement.GetProperty("images").GetArrayLength());
            Assert.Single(manifest.RootElement.GetProperty("generatedSlopeImages").EnumerateArray());
            var unknown = Path.Combine(directory, "unknown.jar");
            P8SceneFileTests.WriteJar(unknown, resources);
            Assert.Throws<InvalidDataException>(() => P8SceneFile.Read(unknown));
        });
    }

    [Theory]
    [InlineData("trailing-empty")]
    [InlineData("truncated-positive")]
    [InlineData("negative-id")]
    [InlineData("missing-id")]
    [InlineData("oversized-list")]
    [InlineData("nonempty-layer-zero")]
    public void MalformedIndividualReferencesRejectBeforeAnyOutput(string kind)
    {
        WithFixture((_, directory, resources, canvas) =>
        {
            switch (kind)
            {
                case "trailing-empty": resources[91] = [0, 0, 1]; break;
                case "truncated-positive": resources[93] = resources[93][..^1]; break;
                case "negative-id": resources[180] = Ints(-2); break;
                case "missing-id": resources[180] = Ints(250); break;
                case "oversized-list": resources[180] = Ints(Enumerable.Repeat(-1, 4097).ToArray()); break;
                case "nonempty-layer-zero": resources[177] = Ints(-1, -1, 93); break;
            }

            var malformed = Path.Combine(directory, "malformed.jar");
            P8SceneFileTests.WriteJar(malformed, resources, canvasBytes: canvas);
            Assert.Throws<InvalidDataException>(() => P8SceneFile.Read(malformed));
            var output = Path.Combine(directory, "rejected-output");
            Assert.Equal(1, P8SceneCommand.Execute(malformed, output));
            Assert.False(Directory.Exists(output));
        });
    }

    [Fact]
    public void RepeatedResourceIdsStillRespectTheAggregateDecodedPixelBudget()
    {
        WithFixture((_, directory, resources, canvas) =>
        {
            var body = InfospaceImageBankTests.Body(1024, 1024, [0, 0, 0], [0, .. Enumerable.Repeat((byte)127, 8192)]);
            resources[93] = InfospaceImageBankTests.Bank(body);
            resources[178] = Ints(Enumerable.Repeat(93, 17).ToArray());
            var large = Path.Combine(directory, "large.jar");
            P8SceneFileTests.WriteJar(large, resources, canvasBytes: canvas);
            var error = Assert.Throws<InvalidDataException>(() => P8SceneFile.Read(large));
            Assert.Contains("decoded-pixel bounds", error.Message, StringComparison.Ordinal);
        });
    }

    private void WithFixture(Action<string, string, Dictionary<int, byte[]>, byte[]> action)
    {
        var reference = MobileCorpus.Package(paths.SampleBuildsDir, "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a",
            Path.Combine("Tony Hawk's Project 8 (J2ME - Variants)", "Variants", "04668905f46a41212fba074ed081d9d1dd28cab71873ca7046ed155d13095e6a"));
        Assert.SkipWhen(!File.Exists(reference), "Mobile corpus unavailable.");
        using var jar = ZipFile.OpenRead(reference);
        using var stream = jar.GetEntry("a.class")!.Open();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        var canvas = buffer.ToArray();
        var resources = P8CachedSlopeTests.ReducedFixture();
        resources[91] = [0, 0];
        resources[177] = Ints(-1, -1, -1);
        resources[178] = Ints(93);
        resources[180] = Ints(91, -1, 93);
        resources[182] = Ints(177, 178, 180, -1, -1, -1, -1, -1, -1, -1);
        resources[183] = resources[101];
        resources[184] = resources[102];
        var directory = Path.Combine(Path.GetTempPath(), "p8-individual-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var input = Path.Combine(directory, "original.jar");
            P8SceneFileTests.WriteJar(input, resources, canvasBytes: canvas);
            var file = P8SceneFile.Read(input);
            Assert.Equal(5, file.Levels.Count);
            P8SceneRenderer.Preflight(file, file.Levels[0], new P8SceneView(0, 0, 96, 65));
            action(input, directory, resources, canvas);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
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