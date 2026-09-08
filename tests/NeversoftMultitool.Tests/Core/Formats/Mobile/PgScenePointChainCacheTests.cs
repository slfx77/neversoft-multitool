using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class PgScenePointChainCacheTests(TestPaths paths)
{
    [CorpusFact]
    public void AllCachedOriginalsMatchIndependentBoundsAndEveryGeneratedPixelDigest()
    {
        using var golden = Golden();
        var packages = 0;
        var images = 0;
        var pixels = 0;
        foreach (var row in golden.RootElement.GetProperty("variants").EnumerateArray())
        {
            var source = PgSceneSource.Read(Input(row));
            Assert.Equal(row.GetProperty("package").GetString(), source.PackageSha256);
            var actual = PgScenePointChainCache.Generate(source, TestContext.Current.CancellationToken);
            var expected = row.GetProperty("pointChains").EnumerateArray().ToArray();
            Assert.Equal(expected.Length, actual.Count);
            for (var index = 0; index < actual.Count; index++)
            {
                var chain = actual[index];
                var proof = expected[index];
                Assert.Equal(proof.GetProperty("layer").GetInt32(), chain.Layer);
                Assert.Equal(proof.GetProperty("index").GetInt32(), chain.Definition);
                Assert.Equal(proof.GetProperty("nativeBounds")[0].GetInt32(), chain.NativeBounds.X);
                Assert.Equal(proof.GetProperty("nativeBounds")[1].GetInt32(), chain.NativeBounds.Y);
                Assert.Equal(8, chain.SourceScaleIndex);
                Assert.Equal(row.GetProperty("projection").GetInt32(), chain.ProjectionDivisor);
                var segments = proof.GetProperty("cachedSegments").EnumerateArray().ToArray();
                Assert.Equal(segments.Length, chain.Segments.Count);
                for (var segment = 0; segment < segments.Length; segment++)
                {
                    var expectedSegment = segments[segment];
                    var rendered = chain.Segments[segment];
                    Assert.Equal(expectedSegment.GetProperty("segment").GetInt32(), rendered.Index);
                    Assert.Equal(expectedSegment.GetProperty("width").GetInt32(), rendered.Width);
                    Assert.Equal(expectedSegment.GetProperty("height").GetInt32(), rendered.Height);
                    Assert.Equal(expectedSegment.GetProperty("generated").GetBoolean(), rendered.Generated);
                    if (!rendered.Generated)
                    {
                        Assert.Null(rendered.File);
                        Assert.Empty(rendered.Pixels);
                        continue;
                    }

                    Assert.Equal(expectedSegment.GetProperty("rgbaSha256").GetString(), rendered.RgbaSha256);
                    Assert.Equal(rendered.RgbaSha256, Convert.ToHexStringLower(SHA256.HashData(rendered.Pixels)));
                    Assert.Equal(rendered.Width * rendered.Height * 4, rendered.Pixels.Length);
                    Assert.Equal(36, rendered.DrawAnchor);
                    Assert.True(rendered.PaletteZeroTransparent);
                    Assert.Equal(new byte[] { 255, 0, 255 }, rendered.PaletteZeroRgb);
                    images++;
                    pixels += rendered.Width * rendered.Height;
                }
            }

            packages++;
        }

        Assert.Equal((21, 420, 136961), (packages, images, pixels));
    }

    [CorpusFact]
    public void OversizedSourcePointChainIsRejectedBeforeImageAllocationAndCancellationPropagates()
    {
        using var golden = Golden();
        var input = Input(golden.RootElement.GetProperty("variants")[0]);
        var source = PgSceneSource.Read(input);
        Assert.Throws<OperationCanceledException>(() =>
            PgScenePointChainCache.Generate(source, new CancellationToken(true)));
        var definition = source.Data.Definitions.SelectMany(group => group.Records)
            .First(record => (record.Flags & 8) != 0);
        var resource = source.Resources.Single(item => item.ResourceId == source.Data.Bindings.MatrixResource + 4);
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "pg-cache-test-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        try
        {
            var modified = Path.Combine(root, "modified.jar");
            using (var original = ZipFile.OpenRead(input))
            using (var output = ZipFile.Open(modified, ZipArchiveMode.Create))
                foreach (var entry in original.Entries)
                {
                    using var from = entry.Open();
                    using var memory = new MemoryStream();
                    from.CopyTo(memory);
                    var bytes = memory.ToArray();
                    if (entry.FullName == resource.Archive)
                    {
                        var at = checked((int)resource.ArchiveOffset + definition.Offset + 5);
                        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(at), short.MinValue);
                        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(at + 2), short.MinValue);
                        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(at + 4), short.MaxValue);
                        BinaryPrimitives.WriteInt16BigEndian(bytes.AsSpan(at + 6), short.MaxValue);
                    }

                    using var to = output.CreateEntry(entry.FullName).Open();
                    to.Write(bytes);
                }

            var changed = PgSceneSource.Read(modified);
            Assert.False(changed.IsKnownOriginalPackage);
            Assert.Contains("pixel budget",
                Assert.Throws<InvalidDataException>(() => PgScenePointChainCache.Generate(changed)).Message);
            Assert.Equal(source.PackageSha256, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(input))));
        }
        finally
        {
            if (Path.GetDirectoryName(root) !=
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) ||
                !Path.GetFileName(root).StartsWith("pg-cache-test-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected temporary directory.");
            Directory.Delete(root, true);
        }
    }

    private JsonDocument Golden()
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles,
            "Original PG corpus and independent caches required.");
        return JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgPointChains.json")));
    }

    private string Input(JsonElement row)
    {
        return Path.Combine(paths.SampleBuildsDir!, row.GetProperty("outputPath").GetString()!, "original.jar");
    }
}