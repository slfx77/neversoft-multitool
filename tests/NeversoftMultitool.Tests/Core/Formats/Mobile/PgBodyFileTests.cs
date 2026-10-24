using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgBodyFileTests(TestPaths paths)
{
    private static readonly int[] ExpectedOrderTransition = [2, 0];
    private static readonly int[] ExpectedComponentPair = [4, 5];

    [Theory]
    [InlineData(5, 28, 20)]
    [InlineData(6, 31, 40)]
    [InlineData(8, 36, 160)]
    public void AllThreePackedLayoutsRetainTwoRootsCodesAndPgClipHeaders(int bits, int stride, int angle)
    {
        var file = PgBodyFile.Parse(Fixture(bits, stride), 95, bits, stride, TestContext.Current.CancellationToken);
        var data = file.Data;
        Assert.Equal([0, 2], data.Joints.Where(joint => joint.Parent == -1).Select(joint => joint.Index));
        Assert.Equal((25, 23, 102), (data.Joints.Count, data.Poses[0].Codes.Count, data.RadialBits));
        Assert.Equal((399, 599), (data.Joints[0].Maximum, data.Joints[2].Maximum));
        Assert.Equal((angle, 128), (data.Poses[0].Codes[0].Angle, data.Poses[0].Codes[0].Radial));
        var clip = data.Clips[0];
        Assert.Equal((2, -7, -257), (clip.Mode, clip.DurationUnits50Ms, clip.SpeedCoefficient));
        Assert.Equal([0, 65535, 29125, 29125], clip.Keys.Select(key => key.Phase));
        Assert.True(clip.Nonmonotonic);
        Assert.Equal(5, clip.Keys[0].Offset);
        Assert.Equal("a5a5a5a5a5a5a5a5a5a5a5a5", clip.Keys[0].Selectors);
        Assert.Empty(clip.Keys[^1].Selectors);
        Assert.Equal(24, data.Clips[1].Keys[0].Selectors.Length);
        Assert.Equal([1, 0], data.Orders.Select(order => order.Index));
        Assert.Equal(ExpectedOrderTransition, data.OrderTransitions[0].Records[1]);
        Assert.Equal(9, data.Resources.Count);
    }

    [Fact]
    public void PgMetricsRetainMirrorAndIndependentRotationCountsWithInclusiveFloorStrideCrops()
    {
        var file = PgBodyFile.Parse(Fixture(), 95, 8, 36, TestContext.Current.CancellationToken);
        var atlas = Assert.Single(file.Data.Atlases);
        Assert.Equal((12, 18), (file.Data.Groups.Count, file.Data.Components.Count));
        Assert.Equal((5, 3, 2, 6, 2), (atlas.Width, atlas.Height, atlas.CellWidth, atlas.Rotations, atlas.CellCount));
        Assert.Equal((42, -1, 7, -1), (atlas.Length, atlas.Bend, atlas.Extent, atlas.Mirror));
        Assert.Equal(65535, file.Data.Groups[0].UnusedSecondOffset);
        Assert.True(atlas.Transparent);
        Assert.Equal("indexed-rle-2", atlas.Mode);
        // The second cell starts at x=3; rounding the stride reads authored padding at x=4.
        Assert.Equal(new byte[] { 0, 255, 0, 255, 0, 0, 255, 255 }, atlas.Cells[1].Pixels);
        Assert.Equal((0, 10), (atlas.RecordOffset, atlas.ImageOffset));
        Assert.Equal(ExpectedComponentPair, file.Data.Components[0].Pairs[2]);
    }

    [Theory]
    [InlineData("joint-truncated")]
    [InlineData("forward-parent")]
    [InlineData("radial-width")]
    [InlineData("pose-stride")]
    [InlineData("offset-overlap")]
    [InlineData("clip-truncated")]
    [InlineData("missing-pose")]
    [InlineData("bad-mode")]
    [InlineData("lookup-trailing")]
    [InlineData("component-joint")]
    [InlineData("metric-outside")]
    [InlineData("inverted-crop")]
    [InlineData("crop-outside")]
    [InlineData("atlas-truncated")]
    [InlineData("order-duplicate")]
    [InlineData("order-component")]
    [InlineData("transition-count")]
    public void MalformedResourceBoundariesAndReferencesRejectWithControlledErrors(string problem)
    {
        var resources = Fixture();
        Assert.Equal(2, PgBodyFile.Parse(resources, 95, 8, 36, TestContext.Current.CancellationToken).Data.Clips.Count);
        switch (problem)
        {
            case "joint-truncated": resources[95] = resources[95][..^1]; break;
            case "forward-parent": resources[95][2] = 1; break;
            case "radial-width": resources[96][2] = 1; break;
            case "pose-stride": resources[99] = resources[99][..^1]; break;
            case "offset-overlap": resources[100][3]--; break;
            case "clip-truncated": resources[101] = resources[101][..^1]; break;
            case "missing-pose": resources[101][5] = 1; break;
            case "bad-mode": resources[101][0] = 3; break;
            case "lookup-trailing": resources[97] = [.. resources[97], 0]; break;
            case "component-joint": resources[97][50] = 25; break;
            case "metric-outside":
                resources[97][0] = 255;
                resources[97][1] = 255;
                break;
            case "inverted-crop": resources[102][0] = 2; break;
            case "crop-outside": resources[102][2] = 2; break;
            case "atlas-truncated": resources[102] = resources[102][..^1]; break;
            case "order-duplicate": resources[103][21] = 1; break;
            case "order-component": resources[103][3] = 18; break;
            case "transition-count": resources[103][40] = 3; break;
        }

        Assert.Throws<InvalidDataException>(() => PgBodyFile.Parse(resources, 95, 8, 36, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AtlasAndCropPixelsShareOneBudgetAndCancellationPrecedesAllReads()
    {
        var resources = Fixture();
        Array.Clear(resources[97], 0, 48);
        resources[98] = [2, 4, 1, 0, 1, 0, 0, 0, 4, 1, 0, 1, 0, 0, 0];
        var encoded = InfospaceImageBankTests.Bank(InfospaceImageBankTests.Body(1024, 1024,
            [255, 0, 0], [0, .. Enumerable.Repeat((byte)127, 8192)]));
        byte[] record = [0, 0, 0, 0, .. encoded];
        resources[102] = Enumerable.Range(0, 24).SelectMany(_ => record).ToArray();
        var exception = Assert.Throws<InvalidDataException>(() => PgBodyFile.Parse(resources, 95, 8, 36, TestContext.Current.CancellationToken));
        Assert.Contains("pixel", exception.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<OperationCanceledException>(() => PgBodyFile.Read("unopened.jar", new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() =>
            PgBodyFile.Parse(new Dictionary<int, byte[]>(), 95, 8, 36, new CancellationToken(true)));
    }

    [CorpusFact]
    public void All76OriginalsMatchEveryCanonicalTypedFieldAndDecodedPixelHash()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles, "Mobile corpus and golden files required.");
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgBody.json")));
        var packages = 0;
        var poses = 0;
        var clips = 0;
        var keys = 0;
        var atlases = 0;
        var cells = 0;
        var atlasPixels = 0;
        var cellPixels = 0;
        foreach (var row in golden.RootElement.GetProperty("variants").EnumerateArray())
        {
            var file = PgBodyFile.Read(MobileCorpus.Package(paths.SampleBuildsDir, row.GetProperty("package").GetString()!),
                TestContext.Current.CancellationToken);
            Assert.Equal(row.GetProperty("package").GetString(), file.Data.Package);
            Assert.Equal(row.GetProperty("typedSha256").GetString(), CanonicalHash(file.Data));
            foreach (var resource in file.Data.Resources)
            {
                Assert.Equal(resource.Sha256, Hash(resource.Bytes));
            }

            foreach (var atlas in file.Data.Atlases)
            {
                Assert.Equal(atlas.RgbaSha256, Hash(atlas.Pixels));
                foreach (var cell in atlas.Cells)
                {
                    Assert.Equal(cell.RgbaSha256, Hash(cell.Pixels));
                }
            }

            var data = file.Data;
            packages++;
            poses += data.Poses.Count;
            clips += data.Clips.Count;
            keys += data.Clips.Sum(clip => clip.Keys.Count);
            atlases += data.Atlases.Count;
            cells += data.Atlases.Sum(atlas => atlas.Cells.Count);
            atlasPixels += data.Atlases.Sum(atlas => atlas.Width * atlas.Height);
            cellPixels += data.Atlases.Sum(atlas => atlas.Cells.Sum(cell => cell.Width * cell.Height));
        }

        Assert.Equal((76, 30280, 5232, 44684, 2432, 12076, 4006574, 1838445),
            (packages, poses, clips, keys, atlases, cells, atlasPixels, cellPixels));
    }

    internal static string CanonicalHash(PgBodyData data)
    {
        using var document =
            JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(data, PgBodyJsonContext.Default.PgBodyData));
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(document.RootElement, writer);
        }

        return Hash(buffer.ToArray());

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

    internal static Dictionary<int, byte[]> Fixture(int angleBits = 8, int stride = 36)
    {
        byte[] hierarchy =
        [
            255, 255, 0, 255, 255, 255, 2, 255, 2, 255, 4, 255, 5, 255, 6, 255, 7, 255, 0, 255, 2, 3, 3, 255, 6, 255,
            10, 255, 11, 255, 12, 255, 6, 12, 13, 255, 14, 255, 16, 255, 15, 255, 17, 255, 19, 255, 20, 255, 22, 255
        ];
        byte[] lengths =
            [1, 143, 79, 2, 87, 6, 16, 19, 11, 24, 19, 39, 6, 46, 13, 46, 39, 29, 13, 39, 16, 29, 24, 16, 24, 12, 12];
        var poses = new byte[stride * 2];
        poses[0] = 0xa0;
        poses[(23 * angleBits + 7) / 8] = 0x80;
        poses[stride] = 0xe0;
        var clips = new List<byte> { 2, 4, 249, 255, 254 };
        foreach (var (pose, phase, index) in new[] { (0, 0, 0), (1, 65535, 1), (0, 29125, 2), (1, 29125, 3) })
        {
            Word(clips, pose);
            Word(clips, phase);
            if (index != 3)
            {
                clips.AddRange(Enumerable.Repeat((byte)0xa5, 12));
            }
        }

        var offsets = new List<byte>();
        Word(offsets, 0);
        Word(offsets, clips.Count);
        clips.AddRange([0, 1, 10, 0, 0]);
        Word(clips, 0);
        Word(clips, 0);
        clips.AddRange(new byte[12]);
        var lookup = new List<byte>();
        for (var part = 0; part < 12; part++)
        {
            Word(lookup, part == 0 ? 0 : 8);
            Word(lookup, 65535);
        }

        for (var index = 0; index < 18; index++)
        {
            lookup.AddRange([0, index == 0 ? (byte)3 : (byte)0, 0, 1]);
            if (index == 0)
            {
                lookup.AddRange([2, 3, 4, 5]);
            }
        }

        byte[] indices = [1, 2, 3, 0, 0, 2, 3, 1, 2, 0, 3, 1, 2, 3, 0];
        var packed = InfospaceImageBankTests.Body(5, 3, [255, 0, 255, 255, 0, 0, 0, 255, 0, 0, 0, 255],
            [0, .. indices.Select(index => (byte)(index << 6))]);
        byte[] atlas = [0, 0, 1, 2, 1, 1, 1, 2, .. InfospaceImageBankTests.Bank(packed)];
        var orders = new List<byte> { 2, 18, 1 };
        orders.AddRange(Enumerable.Range(0, 18).Select(index => (byte)index));
        orders.Add(0);
        orders.AddRange(Enumerable.Range(0, 18).Reverse().Select(index => (byte)index));
        orders.AddRange([2, 2, 0, 1, 2, 0, 0]);
        return new Dictionary<int, byte[]>
        {
            [95] = hierarchy,
            [96] = lengths,
            [97] = lookup.ToArray(),
            [98] = [1, 6, 2, 0, 42, 255, 7, 255, 0],
            [99] = poses,
            [100] = offsets.ToArray(),
            [101] = clips.ToArray(),
            [102] = atlas,
            [103] = orders.ToArray()
        };
    }

    private static void Word(List<byte> target, int value)
    {
        target.Add((byte)(value >> 8));
        target.Add((byte)value);
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}