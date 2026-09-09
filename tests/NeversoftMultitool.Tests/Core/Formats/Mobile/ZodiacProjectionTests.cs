using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacProjectionTests(TestPaths paths)
{
    [Theory]
    [InlineData(-1, 0, 0, 0, 0, 1, 0, 1, 0, 0)]
    [InlineData(3, -8, 7, -513, 511, -524, 502, 5, -3, 1)]
    [InlineData(int.MinValue, int.MaxValue, -256, int.MaxValue, int.MinValue, 2147483646, -2147483392, 1, 8388607,
        -8388607)]
    [InlineData(int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, -1, 2, 8388607, -1)]
    public void RawProjection_PreservesSignedHalfRoundingAndNativeOverflow(int x, int y, int z, int originU,
        int originV,
        int u, int v, int depth, int imageX, int imageY)
    {
        var actual = ZodiacProjection.ProjectRaw(new ZodiacNativeData.Point(x, y, z), originU, originV);
        Assert.Equal(new ZodiacProjection.ProjectedPoint(u, v, depth), actual);
        Assert.Equal(imageX, actual.ImageX);
        Assert.Equal(imageY, actual.ImageY);
    }

    [Theory]
    [InlineData(-257, -1)]
    [InlineData(-256, -1)]
    [InlineData(-255, 0)]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(256, 1)]
    [InlineData(int.MaxValue, -8388608)]
    public void RiderThreshold_UsesNativeCeilingAndExplicitActorState(int rawDepth, int expected)
    {
        var point = new ZodiacProjection.ProjectedPoint(0, 0, rawDepth);
        Assert.Equal(expected, point.OcclusionDepth);
        Assert.Equal(expected, point.RiderOcclusionDepth(0));
        Assert.Equal(expected - 3, point.RiderOcclusionDepth(3));
        Assert.Equal(expected - 9, point.RiderOcclusionDepth(5));
        Assert.Equal(expected, point.RiderOcclusionDepth(255));
    }

    [Fact]
    public void UnknownSourceCannotAcquireProfileAndCancellationPrecedesHashing()
    {
        Assert.Throws<NotSupportedException>(() => ZodiacProjection.ReadProfiles([], TestContext.Current.CancellationToken));
        Assert.Throws<NotSupportedException>(() => ZodiacProjection.ReadProfiles(ZodiacNativeFixture.Image(), TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => ZodiacProjection.ReadProfiles([], new CancellationToken(true)));
    }

    [CorpusFact]
    public void All6417SourcePointsAndNineOriginsMatchIndependentReference()
    {
        var token = TestContext.Current.CancellationToken;
        var source = ZodiacNativeData.Parse(ZodiacCorpus.ReadPrc(paths), token);
        var profiles = ZodiacProjection.ReadProfiles(source.ArmImage, token);
        using var golden = ReadGolden(paths);
        using var all = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var count = 0;
        foreach (var expected in golden.RootElement.GetProperty("levels").EnumerateArray())
        {
            var index = expected.GetProperty("index").GetInt32();
            var profile = profiles[index];
            var level = source.Levels[index];
            Assert.Equal(expected.GetProperty("name").GetString(), profile.Name);
            Assert.Equal(expected.GetProperty("parent_offset").GetInt32(), profile.ParentOffset);
            Assert.Equal(expected.GetProperty("definition_offset").GetInt32(), profile.DefinitionOffset);
            Assert.Equal(expected.GetProperty("origin_offset").GetInt32(), profile.OriginOffset);
            Assert.Equal(expected.GetProperty("origin")[0].GetInt32(), profile.OriginU);
            Assert.Equal(expected.GetProperty("origin")[1].GetInt32(), profile.OriginV);
            Assert.Equal(expected.GetProperty("parent_image_size")[0].GetInt32(), profile.ImageWidth);
            Assert.Equal(expected.GetProperty("parent_image_size")[1].GetInt32(), profile.ImageHeight);
            using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            foreach (var rail in level.Rails)
            {
                foreach (var point in new[] { rail.P0, rail.P1, rail.Centre })
                {
                    var actual = profile.ProjectRaw(point);
                    var data = new byte[12];
                    BinaryPrimitives.WriteInt32LittleEndian(data, actual.FixedU);
                    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), actual.FixedV);
                    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), actual.FixedDepth);
                    digest.AppendData(data);
                    all.AppendData(data);
                    count++;
                }
            }

            Assert.Equal(expected.GetProperty("projected_fixed_points_sha256").GetString(),
                Convert.ToHexStringLower(digest.GetHashAndReset()));
            if (index == 7)
            {
                continue;
            }

            var svg = XDocument.Parse(Encoding.UTF8.GetString(ZodiacProjection.WriteRailSvg(profile, level, token)));
            XNamespace ns = "http://www.w3.org/2000/svg";
            Assert.Equal(expected.GetProperty("rail_count").GetInt32(), svg.Descendants(ns + "g").Count());
            Assert.Equal(expected.GetProperty("line_count").GetInt32(), svg.Descendants(ns + "line").Count());
            Assert.Equal(2 * (level.Rails.Count - expected.GetProperty("line_count").GetInt32()),
                svg.Descendants(ns + "circle").Count());
            Assert.Equal("scene.png", Assert.Single(svg.Descendants(ns + "image")).Attribute("href")!.Value);
        }

        Assert.Equal(6417, count);
        Assert.Equal(golden.RootElement.GetProperty("projected_fixed_points_sha256").GetString(),
            Convert.ToHexStringLower(all.GetHashAndReset()));
        source.ArmImage[0x15330] ^= 1;
        Assert.Throws<NotSupportedException>(() => ZodiacProjection.ReadProfiles(source.ArmImage));
    }

    [CorpusFact]
    public void SceneBindingsRequireExactPayloadsAndRetainShopAtlasMismatch()
    {
        var token = TestContext.Current.CancellationToken;
        var source = ZodiacNativeData.Parse(ZodiacCorpus.ReadPrc(paths), token);
        var archive = ReadArchive(paths);
        var bindings = ZodiacProjection.ReadSceneArchive(source.ArmImage, archive, token);
        Assert.Equal(9, bindings.Count);
        Assert.Equal(8, bindings.Count(binding => binding.DimensionsMatch));
        var shop = bindings[7];
        Assert.Equal((240, 160), (shop.Projection.ImageWidth, shop.Projection.ImageHeight));
        Assert.Equal((480, 960), (shop.Scene.Width, shop.Scene.Height));
        Assert.Throws<InvalidDataException>(() => ZodiacProjection.WriteRailSvg(shop.Projection, source.Levels[7]));
        Assert.Throws<OperationCanceledException>(() =>
            ZodiacProjection.WriteRailSvg(bindings[0].Projection, source.Levels[0], new CancellationToken(true)));
        var first = bindings[0].Entry;
        // The initial token is a literal header run. Changing its data keeps LVC well-formed but changes the authored revision.
        archive[checked((int)first.Offset + 6)] ^= 1;
        Assert.Throws<NotSupportedException>(() => ZodiacProjection.ReadSceneArchive(source.ArmImage, archive, token));
    }

    internal static JsonDocument ReadGolden(TestPaths paths)
    {
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "ZodiacProjection.json")));
    }

    internal static byte[] ReadArchive(TestPaths paths)
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "mobile-catalog.json")));
        var variant = catalog.RootElement.GetProperty("variants").EnumerateArray().FirstOrDefault(row =>
            row.GetProperty("status").GetString() == "imported" &&
            row.GetProperty("title").GetProperty("id").GetString() == "thps4-zodiac");
        Assert.SkipWhen(variant.ValueKind == JsonValueKind.Undefined, "Imported Zodiac corpus unavailable.");
        var directory = Path.Combine(root, variant.GetProperty("outputPath").GetString()!);
        return File.ReadAllBytes(Directory.GetFiles(directory, "THSL.dat", SearchOption.AllDirectories).Single());
    }
}