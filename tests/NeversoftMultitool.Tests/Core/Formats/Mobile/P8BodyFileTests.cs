using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class P8BodyFileTests(TestPaths paths)
{
    [Fact]
    public void CancellationIsObservedBeforeParsingOrOpeningInput()
    {
        var token = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => P8BodyFile.Parse([], [], [], 57, token: token));
        Assert.Throws<OperationCanceledException>(() => P8BodyFile.Read("unopened.jar", token));
    }

    [Fact]
    public void InclusiveCropsUseNativeFloorStrideAndRetainQuarterTurnAnchors()
    {
        var (lookup, metrics, data) = Fixture();
        var file = P8BodyFile.Parse(lookup, metrics, data, 57, token: TestContext.Current.CancellationToken);
        var atlas = Assert.Single(file.Data.Atlases);
        Assert.Equal((5, 3, 2, 8), (atlas.Width, atlas.Height, atlas.CellWidth, atlas.RotationCount));
        Assert.Equal((56, 0, 10, data.Length - 10),
            (atlas.ResourceId, atlas.RecordOffset, atlas.ImageOffset, atlas.EncodedLength));
        Assert.Equal((42, -1, 7), (atlas.Length, atlas.Bend, atlas.Extent));
        Assert.True(atlas.PaletteZeroTransparent);
        Assert.Equal(0xff00ff, atlas.PaletteZeroColor);
        Assert.Equal(2, atlas.Cells.Count);
        Assert.Equal(
            new byte[]
            {
                255, 0, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 0, 0, 255, 255, 255, 0, 0, 255
            }, atlas.Cells[0].Pixels);
        // The second crop starts at X=3. Ceil/rounded stride would incorrectly read padding at X=4.
        var cell = atlas.Cells[1];
        Assert.Equal(new byte[] { 0, 255, 0, 255, 0, 0, 255, 255 }, cell.Pixels);
        Assert.Equal([
            new(1, 0, 1, 2, 0, 0, 2, 3), new(3, 90, 2, 1, -1, 0, 3, 2),
            new(5, 180, 1, 2, -1, -1, 2, 3), new(7, 270, 2, 1, 0, -1, 3, 2)
       ], cell.Orientations);
        Assert.Equal(30, file.Data.Groups.Count);
        Assert.Equal(26, file.Data.Components.Count);
        var component = file.Data.Components[0];
        Assert.Equal(new P8BodyJointPair(0, 1), component.Direction);
        Assert.Equal(new P8BodyJointPair(2, 3), component.Bend);
        Assert.Equal(new P8BodyJointPair(4, 5), component.Extent);
    }

    [Fact]
    public void ExplicitEmptyAtlasRetainsRectanglesAndMetricsWithoutInventingCells()
    {
        var (lookup, metrics, _) = Fixture();
        var file = P8BodyFile.Parse(lookup, metrics, [0, 0, 1, 2, 1, 1, 1, 2, 0, 0], 57, token: TestContext.Current.CancellationToken);
        var atlas = Assert.Single(file.Data.Atlases);
        Assert.Equal(2, atlas.Rectangles.Count);
        Assert.Empty(atlas.Cells);
        Assert.Empty(atlas.Pixels);
        Assert.Null(atlas.FileName);
        Assert.Null(atlas.RgbaSha256);
        Assert.Equal(8, atlas.RotationCount);
    }

    [Theory]
    [InlineData("lookup-truncated")]
    [InlineData("lookup-trailing")]
    [InlineData("unknown-flags")]
    [InlineData("bad-joint")]
    [InlineData("bad-group")]
    [InlineData("too-many-variants")]
    [InlineData("rotation-count")]
    [InlineData("inverted-crop")]
    [InlineData("crop-outside-cell")]
    [InlineData("image-truncated")]
    [InlineData("image-trailing")]
    public void MalformedReferencesCountsAndCropsReject(string problem)
    {
        var (lookup, metrics, data) = Fixture();
        Assert.Single(P8BodyFile.Parse(lookup, metrics, data, 57, token: TestContext.Current.CancellationToken).Data.Atlases);
        switch (problem)
        {
            case "lookup-truncated": lookup = lookup[..^1]; break;
            case "lookup-trailing": lookup = [.. lookup, 0]; break;
            case "unknown-flags": lookup[61] = 4; break;
            case "bad-joint": lookup[62] = 25; break;
            case "bad-group":
                lookup[0] = 255;
                lookup[1] = 255;
                break;
            case "too-many-variants": metrics[0] = 65; break;
            case "rotation-count": metrics[1] = 7; break;
            case "inverted-crop": data[0] = 2; break;
            case "crop-outside-cell": data[2] = 2; break;
            case "image-truncated": data = data[..^1]; break;
            case "image-trailing": data = [.. data, 0]; break;
        }

        Assert.Throws<InvalidDataException>(() => P8BodyFile.Parse(lookup, metrics, data, 57, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AtlasesAndCropsShareTheDecodedPixelBudget()
    {
        var (lookup, _, _) = Fixture();
        Array.Clear(lookup, 0, 60);
        var body = InfospaceImageBankTests.Body(1024, 1024, [255, 0, 0], [0, .. Enumerable.Repeat((byte)127, 8192)]);
        var encoded = InfospaceImageBankTests.Bank(body);
        byte[] record = [0, 0, 0, 0, .. encoded];
        var data = Enumerable.Range(0, 30).SelectMany(_ => record).ToArray();
        var error = Assert.Throws<InvalidDataException>(() =>
            P8BodyFile.Parse(lookup, [1, 4, 1, 0, 1, 0, 0], data, 57, token: TestContext.Current.CancellationToken));
        Assert.Contains("pixel", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImportedP8All88BodyAtlasesCellsAndSelectionMetadataMatchIndependentCanonicalData()
    {
        var directory = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Project 8 (J2ME - Variants)",
            "Variants");
        Assert.SkipWhen(!Directory.Exists(directory), "Mobile corpus unavailable.");
        var hashes = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var atlasCount = 0;
        var cellCount = 0;
        var atlasPixels = 0;
        var cellPixels = 0;
        var modes = new Dictionary<string, int>();
        foreach (var path in Directory.EnumerateFiles(directory, "original.jar", SearchOption.AllDirectories))
        {
            var file = P8BodyFile.Read(path, TestContext.Current.CancellationToken);
            var data = file.Data;
            Assert.Equal(30, data.Groups.Count);
            Assert.Equal(26, data.Components.Count);
            atlasCount += data.Atlases.Count;
            cellCount += data.Atlases.Sum(item => item.Cells.Count);
            atlasPixels += data.Atlases.Sum(item => item.Width * item.Height);
            cellPixels += data.Atlases.Sum(item => item.Cells.Sum(cell => cell.Width * cell.Height));
            modes[file.CacheMode] = modes.GetValueOrDefault(file.CacheMode) + 1;
            hashes.Add(Path.GetFileName(Path.GetDirectoryName(path))!, CanonicalHash(data));
        }

        Assert.Equal(88, hashes.Count);
        Assert.Equal((2267, 11853, 2748482, 1320446), (atlasCount, cellCount, atlasPixels, cellPixels));
        Assert.Equal(54, modes["runtime-rotations"]);
        Assert.Equal(30, modes["cached-rotations"]);
        Assert.Equal(4, modes["cached-sheet"]);
        var canonical = string.Join('\n', hashes.Select(item => item.Key + "\t" + item.Value));
        Assert.Equal("ee8f1edf18cc1540be1d0609f7d155e0f4af98abe345d7b7235da4f6d927fa26",
            Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
    }

    private static string CanonicalHash(P8BodyData data)
    {
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(data, P8BodyJsonContext.Default.P8BodyData));
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(document.RootElement, writer);
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.ToArray()));

        static void Write(JsonElement element, Utf8JsonWriter writer)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(item => item.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(property.Value, writer);
                }

                writer.WriteEndObject();
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var item in element.EnumerateArray())
                {
                    Write(item, writer);
                }

                writer.WriteEndArray();
            }
            else
            {
                element.WriteTo(writer);
            }
        }
    }

    internal static (byte[] Lookup, byte[] Metrics, byte[] Atlas) Fixture()
    {
        var lookup = new List<byte>();
        for (var i = 0; i < 30; i++)
        {
            lookup.Add(0);
            lookup.Add(i == 0 ? (byte)0 : (byte)7);
        }

        for (var i = 0; i < 26; i++)
        {
            lookup.AddRange([0, i == 0 ? (byte)3 : (byte)0, 0, 1]);
            if (i == 0)
            {
                lookup.AddRange([2, 3, 4, 5]);
            }
        }

        byte[] indices = [1, 2, 3, 0, 0, 2, 3, 1, 2, 0, 3, 1, 2, 3, 0];
        var body = InfospaceImageBankTests.Body(5, 3, [255, 0, 255, 255, 0, 0, 0, 255, 0, 0, 0, 255],
            [0, .. indices.Select(index => (byte)(index << 6))]);
        byte[] data = [0, 0, 1, 2, 1, 1, 1, 2, .. InfospaceImageBankTests.Bank(body)];
        return (lookup.ToArray(), [1, 8, 2, 0, 42, 255, 7, 0], data);
    }
}