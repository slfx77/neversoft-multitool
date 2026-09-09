using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgSceneDataTests(TestPaths paths)
{
    [CorpusFact]
    public void All76PackagesMatchCompleteIndependentDataAndPixelDigests()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles, "Mobile corpus and golden files required.");
        using var golden = Golden();
        var count = 0;
        var areas = 0;
        var placements = 0;
        foreach (var row in golden.RootElement.GetProperty("variants").EnumerateArray())
        {
            var (resources, bindings) = Read(row);
            var actual = PgSceneData.Parse(resources, bindings, TestContext.Current.CancellationToken);
            Assert.Equal(row.GetProperty("completeDataSha256").GetString(), CanonicalHash(actual));
            Assert.Equal(row.GetProperty("sources").GetInt32(), actual.Resources.Count);
            count++;
            areas += actual.Areas.Count;
            placements += actual.Areas.Sum(a => a.Layers.Sum(l => l.Placements.Count));
        }

        Assert.Equal((76, 900, 61839), (count, areas, placements));
    }

    [CorpusFact]
    public void MissingOrMalformedBindingsAndRecordsAreRejected()
    {
        using var golden = Golden();
        var (original, bindings) = Read(golden.RootElement.GetProperty("variants")[0]);

        void Reject(Action<Dictionary<int, byte[]>> change)
        {
            var copy = original.ToDictionary(p => p.Key, p => p.Value.ToArray());
            change(copy);
            Assert.Throws<InvalidDataException>(() => PgSceneData.Parse(copy, bindings));
        }

        Reject(r => r.Remove(bindings.MatrixResource));
        Reject(r => r[bindings.MatrixResource] = r[bindings.MatrixResource][..^1]);
        Reject(r => r[bindings.MatrixResource + 1][0] = 255);
        Reject(r => r[bindings.MatrixResource + 2].AsSpan(4, 4).Clear());
        Reject(r => r[bindings.VisibilityResource][0] = 2);
        Reject(r => r[bindings.MatrixResource + 4][1] = 13);
        Reject(r => r[bindings.ImageBanksResource] = new byte[47]);
        Reject(r => r[bindings.ImageOffsetsResource].AsSpan(8, 4).Fill(255));
        Reject(r => r[bindings.Collectibles[0].ResourceId][0] = 0);
        Reject(r => BinaryPrimitives.WriteUInt32BigEndian(r[bindings.Collectibles[0].ResourceId].AsSpan(16),
            uint.MaxValue));
        var layerId = BinaryPrimitives.ReadInt32BigEndian(original[bindings.MatrixResource].AsSpan(8, 4));
        Reject(r => r[layerId] = r[layerId][..^1]);
        Reject(r => r[layerId][0] = 63);
        var offsetId = BinaryPrimitives.ReadInt32BigEndian(original[bindings.ImageOffsetsResource].AsSpan(8, 4));
        Reject(r => r[offsetId][1] = 1);
        Assert.Throws<OperationCanceledException>(() =>
            PgSceneData.Parse(original, bindings, new CancellationToken(true)));
        Assert.Throws<InvalidDataException>(() => PgSceneData.Parse(original, bindings with { Collectibles = [] }));
    }

    [CorpusFact]
    public void ParsedSourcesAndPixelsRemainStableWhenInputArraysChange()
    {
        using var golden = Golden();
        var (resources, bindings) = Read(golden.RootElement.GetProperty("variants")[0]);
        var actual = PgSceneData.Parse(resources, bindings);
        var before = CanonicalHash(actual);
        foreach (var raw in resources.Values)
        {
            raw.AsSpan().Fill(0xff);
        }

        Assert.Equal(before, CanonicalHash(actual));
        Assert.All(actual.Resources, resource => Assert.Equal(resource.Sha256,
            Convert.ToHexStringLower(SHA256.HashData(resource.Bytes))));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1350, 13500)]
    [InlineData(0xffff94, -1080)]
    [InlineData(0xffffff, -10)]
    [InlineData(0x800000, 83886080)]
    public void CoordinatesRetainMultiplyBeforeNativeSignMask(int raw, int expected)
    {
        Assert.Equal(expected, PgSceneData.WorldCoordinate(raw));
    }

    private JsonDocument Golden()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles, "Mobile corpus and golden files required.");
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgScenes.json")));
    }

    private (Dictionary<int, byte[]> Resources, PgSceneBindings Bindings) Read(JsonElement row)
    {
        var input = Path.Combine(paths.SampleBuildsDir!, row.GetProperty("outputPath").GetString()!, "original.jar");
        using var stream = File.OpenRead(input);
        Assert.Equal(row.GetProperty("package").GetString(), Convert.ToHexStringLower(SHA256.HashData(stream)));
        stream.Position = 0;
        using var jar = new ZipArchive(stream, ZipArchiveMode.Read);
        var resources = new Dictionary<int, byte[]>();
        foreach (var entry in jar.Entries.Where(e =>
                     e.FullName.StartsWith("res", StringComparison.Ordinal) &&
                     e.FullName.EndsWith(".raw", StringComparison.Ordinal)))
        {
            using var source = entry.Open();
            using var bytes = new MemoryStream();
            source.CopyTo(bytes);
            var raw = bytes.ToArray();
            Assert.Equal(raw.Length - 4, (int)BinaryPrimitives.ReadUInt32BigEndian(raw));
            var body = 5 + raw[4] * 10;
            for (var i = 0; i < raw[4]; i++)
            {
                var offset = checked(body + (int)BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(7 + i * 10)));
                var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(11 + i * 10)));
                resources.Add(raw[5 + i * 10], raw.AsSpan(offset, length).ToArray());
            }
        }

        return (resources, new PgSceneBindings(row.GetProperty("matrixResource").GetInt32(),
            row.GetProperty("imageBanksResource").GetInt32(), row.GetProperty("imageOffsetsResource").GetInt32(),
            row.GetProperty("visibilityResource").GetInt32(), row.GetProperty("collectibles").EnumerateArray()
                .Select(p => new PgCollectibleBinding(p.GetProperty("slot").GetInt32(),
                    p.GetProperty("globalSlot").GetInt32(), p.GetProperty("resourceId").GetInt32())).ToArray()));
    }

    private static string CanonicalHash(PgSceneData data)
    {
        var text = new StringBuilder();

        void Add(string role, params object?[] fields)
        {
            text.Append(role);
            foreach (var field in fields)
            {
                text.Append('|').Append(field == null ? "-" : Convert.ToString(field, CultureInfo.InvariantCulture));
            }

            text.Append('\n');
        }

        static string Hex(byte[] bytes)
        {
            return Convert.ToHexStringLower(bytes);
        }

        void Image(PgSceneImage image)
        {
            Add("image", image.Index, image.ResourceId, image.Offset, image.RecordLength,
                image.EncodedLength, image.Width, image.Height, image.EncodedSha256, image.RgbaSha256);
        }

        Add("bindings", data.Bindings.MatrixResource, data.Bindings.ImageBanksResource,
            data.Bindings.ImageOffsetsResource, data.Bindings.VisibilityResource);
        Add("scales", data.Scales.SelectMany(scale => new object[] { scale.X, scale.Y }).ToArray());
        Add("visibility", data.Visibility.Cast<object>().ToArray());
        foreach (var group in data.Definitions)
        {
            Add("group", group.Layer, group.Offset, group.End, group.Records.Count);
            foreach (var record in group.Records)
            {
                Add("definition", record.Index, record.Offset, record.Flags, record.Placeholder ? 1 : 0,
                    Hex(record.RawBytes), Hex(record.Color), record.SlopeRun, record.SlopeRise, record.Points.Count);
                foreach (var point in record.Points)
                {
                    Add("point", point.X, point.Y);
                }
            }
        }

        foreach (var area in data.Areas)
        {
            Add("area", area.Index, area.Backdrop);
            foreach (var layer in area.Layers)
            {
                Add("layer", layer.Index, layer.ResourceId, layer.Placements.Count);
                foreach (var p in layer.Placements)
                {
                    Add("placement", p.Index, p.Offset, p.End, p.Flags, p.Definition, p.DefinitionOffset, p.RawX24,
                        p.RawY24,
                        p.X, p.Y, p.ExtentX, p.ExtentY, Hex(p.RawBytes));
                }
            }
        }

        foreach (var backdrop in data.Backdrops)
        {
            Add("backdrop", backdrop.Index, Hex(backdrop.UpperColor), Hex(backdrop.LowerColor),
                backdrop.Image == null ? 0 : 1);
            if (backdrop.Image != null)
            {
                Image(backdrop.Image);
            }
        }

        foreach (var bank in data.ImageBanks)
        {
            Add("bank", bank.Slot, bank.AtlasResource, bank.OffsetsResource, bank.Images.Count);
            foreach (var image in bank.Images)
            {
                Image(image);
            }
        }

        foreach (var item in data.Collectibles)
        {
            Add("collectible", item.Slot, item.GlobalSlot);
            Image(item.Image);
        }

        foreach (var resource in data.Resources)
        {
            Add("resource", resource.ResourceId, resource.Bytes.Length, resource.Sha256);
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(text.ToString())));
    }
}