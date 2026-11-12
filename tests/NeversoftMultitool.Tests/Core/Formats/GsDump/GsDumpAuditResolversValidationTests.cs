using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.GsDump.Oracle;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.GsDump;

[CollectionDefinition(nameof(GsDumpAuditResolversValidationTests), DisableParallelization = true)]
[Collection(nameof(GsDumpAuditResolversValidationTests))]
public sealed class GsDumpAuditResolversValidationTests
{
    [Fact]
    public void EmptyScreenshotWhoseGeometryWrapsToZero_IsNotEmbedded()
    {
        var dump = GsDumpFile.Parse(BuildDump(65_536, 65_536, []));

        Assert.Equal(65_536, dump.ScreenshotWidth);
        Assert.Equal(65_536, dump.ScreenshotHeight);
        Assert.Empty(dump.ScreenshotPixels);
        Assert.False(GsDumpAuditResolvers.HasEmbeddedScreenshot(dump));
        Assert.Null(GsDumpAuditResolvers.LoadReferencePixels(dump, null));
    }

    [Fact]
    public void OnePixelScreenshot_IsEmbedded()
    {
        var dump = GsDumpFile.Parse(BuildDump(1, 1, [1, 2, 3, 4]));

        Assert.True(GsDumpAuditResolvers.HasEmbeddedScreenshot(dump));
        var reference = GsDumpAuditResolvers.LoadReferencePixels(dump, null);
        Assert.NotNull(reference);
        Assert.Equal(1, reference.Width);
        Assert.Equal(1, reference.Height);
        Assert.Equal(new byte[] { 1, 2, 3, 255 }, reference.Pixels);
    }

    /// <summary>Direct replacement keeps literal rows, transparent RGB, default density and borrowed input.</summary>
    [Fact]
    public void RawPngPreservesRowsAlphaDensityAndReplacement()
    {
        WithOutput(directory =>
        {
            byte[] pixels = [11, 22, 33, 0, 44, 55, 66, 127, 77, 88, 99, 255, 101, 102, 103, 1, 201, 202];
            var original = pixels.ToArray();
            var path = Path.Combine(directory, "rgba.png");
            File.WriteAllBytes(path, new byte[8192]);

            GsDumpAuditResolvers.SaveRgba(path, pixels, 2, 2);

            Assert.Equal(original, pixels);
            Array.Clear(pixels);
            AssertPixels(path, [11, 22, 33, 0, 44, 55, 66, 127, 77, 88, 99, 255, 101, 102, 103, 1]);
            var png = File.ReadAllBytes(path);
            Assert.True(png.Length < 8192);
            Assert.Equal((byte)8, png[24]);
            Assert.Equal((byte)6, png[25]);
            var densityFound = false;
            for (var offset = 8; offset < png.Length;)
            {
                var length = checked((int)BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset)));
                if (png.AsSpan(offset + 4, 4).SequenceEqual("pHYs"u8))
                {
                    Assert.Equal(new byte[] { 0, 0, 14, 196, 0, 0, 14, 196, 1 }, png.AsSpan(offset + 8, length).ToArray());
                    densityFound = true;
                }
                offset = checked(offset + length + 12);
            }
            Assert.True(densityFound);
            Assert.Equal(path, Assert.Single(Directory.GetFiles(directory)));
        });
    }

    /// <summary>Validation precedes truncation and the direct writer still requires an existing parent.</summary>
    [Fact]
    public void RawPngInvalidInputAndMissingParentPreserveExistingOutput()
    {
        WithOutput(directory =>
        {
            var path = Path.Combine(directory, "existing.png");
            byte[] original = [81, 82, 83, 84];
            File.WriteAllBytes(path, original);
            Assert.ThrowsAny<ArgumentException>(() => GsDumpAuditResolvers.SaveRgba(path, [1, 2, 3], 1, 1));
            Assert.ThrowsAny<ArgumentException>(() => GsDumpAuditResolvers.SaveRgba(path, [1, 2, 3, 4], 0, 1));
            Assert.Equal(original, File.ReadAllBytes(path));

            var missingParent = Path.Combine(directory, "absent");
            Assert.Throws<DirectoryNotFoundException>(() => GsDumpAuditResolvers.SaveRgba(
                Path.Combine(missingParent, "rgba.png"), [1, 2, 3, 4], 1, 1));
            Assert.False(Directory.Exists(missingParent));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(directory)));
        });
    }

    /// <summary>The real oracle debug route writes catalog and GS-normalized pixels without rescaling alpha twice.</summary>
    [Fact]
    public void OracleDebugPairPreservesCatalogAndNormalizedDumpPixels()
    {
        WithOutput(directory =>
        {
            byte[] expected = [11, 22, 33, 0, 44, 55, 66, 127, 77, 88, 99, 255, 101, 102, 103, 1];
            using var image = Image.LoadPixelData<Rgba32>(expected, 2, 2);
            using var encoded = new MemoryStream();
            image.SaveAsPng(encoded);
            var catalog = encoded.ToArray();
            var comparer = new GsTextureOracleComparer(_ => catalog, _ => 0x1234, []);
            var audit = new GsTextureDumpAuditRow
            {
                Key = "synthetic", Source = "vram", Tex0 = "0", Texa = "0", ContentHash = 0xabcdef,
                TextureWidth = 2, TextureHeight = 2, Width = 2, Height = 2
            };
            byte[] dump = [11, 22, 33, 0, 44, 55, 66, 64, 77, 88, 99, 128, 101, 102, 103, 1];
            var original = dump.ToArray();
            var previous = Environment.GetEnvironmentVariable("GSORACLE_DEBUG_DIR");
            try
            {
                Environment.SetEnvironmentVariable("GSORACLE_DEBUG_DIR", directory);
                comparer.Add(new GsRuntimeTextureDump(audit, dump));
                Assert.Equal(1, comparer.BuildReport("synthetic").Matches);
                AssertPixels(Path.Combine(directory, "00001234_Match_2x2_00ABCDEF_catalog.png"), expected);
                AssertPixels(Path.Combine(directory, "00001234_Match_2x2_00ABCDEF_dump.png"), expected);
                Assert.Equal(original, dump);
                Assert.Equal(2, Directory.GetFiles(directory).Length);
            }
            finally
            {
                Environment.SetEnvironmentVariable("GSORACLE_DEBUG_DIR", previous);
            }
        });
    }

    // Existing independent 2x2 fixtures from BlendPackageTextureDecodeTests: linear gAMA,
    // transparent colored pixels, unequal rows, RGBA16 quantization boundaries and indexed tRNS.
    private const string CatalogRgba8 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAYAAABytg0kAAAABGdBTUEAAYagMeiWXwAAABpJREFUeJxj4BKRYxDRsGlg+M/A8J+RifkfABw3BDcoe7yyAAAAAElFTkSuQmCC";
    private const string CatalogRgba16 = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACEAYAAAAiJtFnAAAABGdBTUEAAYagMeiWXwAAACVJREFUeJwVx0ERADAIwLCiAFA8lFNu+QXAYCbiOfy5imZWde8ewkANVUAgthUAAAAASUVORK5CYII=";
    private const string CatalogIndexed = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACAgMAAAAP2OW3AAAABGdBTUEAAYagMeiWXwAAAAxQTFRFChQeFCg8/wAAAQIDAtOOngAAAAR0Uk5TAID//puHX3MAAAAMSURBVHicYxBg2AAAAOQAwSeo6FcAAAAASUVORK5CYII=";

    /// <summary>Replay and oracle retain independent first-frame pixels and cache the same catalog identity.</summary>
    /// <param name="encoded">An independently authored PNG covering the old decoder's sample conversion.</param>
    [Theory]
    [InlineData(CatalogRgba8)]
    [InlineData(CatalogRgba16)]
    [InlineData(CatalogIndexed)]
    public void CatalogDecodersPreservePixelsCachesAndMipDiagnostics(string encoded)
    {
        var png = Convert.FromBase64String(encoded);
        var original = png.ToArray();
        using var legacy = Image.Load<Rgba32>(png);
        var expected = new byte[legacy.Width * legacy.Height * 4];
        legacy.CopyPixelDataTo(expected);
        var replayReads = 0;
        var oracleReads = 0;
        var context = new GsDumpAuditRunner.GsTextureContext(
            checksum => { Assert.Equal(0x1234u, checksum); replayReads++; return png; },
            (_, _) => new Ps2GeomTextureResolution(0x1234, "synthetic", "source", "entry"), []);
        var comparer = new GsTextureOracleComparer(
            checksum => { Assert.Equal(0x1234u, checksum); oracleReads++; return png; }, _ => 0x1234, []);
        var dumpPixels = expected.ToArray();
        for (var offset = 3; offset < dumpPixels.Length; offset += 4)
            dumpPixels[offset] = (byte)((expected[offset] * 128 + 127) / 255);

        var texture = Assert.IsType<GsResolvedTexture>(context.ResolveTexture(1));
        Assert.Equal((2, 2), (texture.Width, texture.Height));
        Assert.Equal(0x1234u, texture.Checksum);
        Assert.Equal(expected, texture.Rgba);
        comparer.Add(CatalogDump("first", dumpPixels));
        Assert.Equal(original, png);

        Array.Clear(png); // A cached result must not borrow the resolver's encoded storage.
        Assert.Same(texture, context.ResolveTexture(1));
        Assert.Equal(expected, texture.Rgba);
        comparer.Add(CatalogDump("second", dumpPixels));
        comparer.Add(CatalogDump("mip", new byte[4], textureWidth: 1, textureHeight: 1));
        var report = comparer.BuildReport("synthetic");
        Assert.Equal(2, report.Matches);
        Assert.Equal(1, report.NotComparable);
        Assert.All(report.Rows.Where(row => row.Classification == "Match"), row => Assert.Equal(0d, row.RgbMae));
        var mip = Assert.Single(report.Rows.Where(row => row.Classification == "NotComparable"));
        Assert.Equal("dump texture 1x1 vs catalog 2x2 (mip level?)", mip.Notes);
        Assert.All(report.Rows, row => Assert.Equal(0x1234u, row.Checksum));
        Assert.Equal(1, replayReads);
        Assert.Equal(1, oracleReads);
    }

    /// <summary>Unknown checksums and unavailable encoded textures retain their existing cached-miss behavior.</summary>
    [Fact]
    public void CatalogDecodersRetainMissingTextureCaches()
    {
        var replayReads = 0;
        var oracleReads = 0;
        var context = new GsDumpAuditRunner.GsTextureContext(
            _ => { replayReads++; return null; },
            (tex0, _) => new Ps2GeomTextureResolution(tex0 == 0 ? 0u : 0x1234u, "synthetic", "source", "entry"), []);
        var comparer = new GsTextureOracleComparer(_ => { oracleReads++; return null; }, _ => 0x1234, []);
        Assert.Null(context.ResolveTexture(0));
        Assert.Null(context.ResolveTexture(0));
        Assert.Equal(0, replayReads);
        Assert.Null(context.ResolveTexture(1));
        Assert.Null(context.ResolveTexture(1));
        comparer.Add(CatalogDump("missing-first", new byte[16]));
        comparer.Add(CatalogDump("missing-second", new byte[16]));
        Assert.Equal(1, replayReads);
        Assert.Equal(1, oracleReads);
        var report = comparer.BuildReport("synthetic");
        Assert.Equal(2, report.NotComparable);
        Assert.All(report.Rows, row => Assert.Equal("catalog decode unavailable", row.Notes));
    }

    /// <summary>A malformed later APNG frame fails before cache/report publication; a corrected resolver can retry.</summary>
    [Fact]
    public void CatalogDecodersRejectMalformedLaterFrameWithoutCachingFailure()
    {
        var malformed = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACGFjVEwAAAACAAAAAPONk3AAAAAaZmNUTAAAAAAAAAABAAAAAQAAAAAAAAAAAAEAZAAAGDbW+gAAAA1JREFUeJxjENGwaQAAAcUA+QVQrMIAAAAaZmNUTAAAAAEAAAAAAAAAAQAAAAAAAAAAAAEAZAAAVKe8dgAAABFmZEFUAAAAAnicY2Bg+P8fAAMCAf/1e6XXAAAAAElFTkSuQmCC");
        var original = malformed.ToArray();
        var png = malformed;
        var context = new GsDumpAuditRunner.GsTextureContext(_ => png,
            (_, _) => new Ps2GeomTextureResolution(0x1234, "synthetic", "source", "entry"), []);
        var comparer = new GsTextureOracleComparer(_ => png, _ => 0x1234, []);
        var dump = CatalogDump("retry", new byte[4], textureWidth: 1, textureHeight: 1);
        Assert.Throws<InvalidDataException>(() => context.ResolveTexture(1));
        Assert.Throws<InvalidDataException>(() => comparer.Add(dump));
        Assert.Equal(original, malformed);
        Assert.Empty(comparer.BuildReport("failed").Rows);

        png = Convert.FromBase64String(CatalogRgba8);
        Assert.NotNull(context.ResolveTexture(1));
        comparer.Add(dump);
        Assert.Equal("dump texture 1x1 vs catalog 2x2 (mip level?)",
            Assert.Single(comparer.BuildReport("recovered").Rows).Notes);
    }

    /// <summary>Creates one runtime-source observation, preserving explicit full-texture dimensions.</summary>
    private static GsRuntimeTextureDump CatalogDump(string key, byte[] pixels,
        int textureWidth = 2, int textureHeight = 2) => new(new GsTextureDumpAuditRow
        {
            Key = key, Source = "vram", Tex0 = "1", Texa = "0", TextureWidth = textureWidth,
            TextureHeight = textureHeight, Width = textureWidth, Height = textureHeight
        }, pixels);

    /// <summary>Reads encoded output independently and compares every literal channel in the two rows.</summary>
    private static void AssertPixels(string path, byte[] expected)
    {
        using var image = Image.Load<Rgba32>(path);
        Assert.Equal((2, 2), (image.Width, image.Height));
        var pixels = new byte[16];
        image.CopyPixelDataTo(pixels);
        Assert.Equal(expected, pixels);
    }

    /// <summary>Contains synthetic output beneath this checkout and removes only the owned directory.</summary>
    private static void WithOutput(Action<string> action)
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null) throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        var root = Path.Combine(repository.FullName, "TestOutput");
        var directory = Path.Combine(root, "gs-raw-png-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally { TestDirectoryCleanup.Delete(directory, root, "gs-raw-png-"); }
    }

    private static byte[] BuildDump(uint width, uint height, byte[] screenshotPixels)
    {
        const int headerSize = 36;
        var headerBlockSize = headerSize + screenshotPixels.Length;
        var raw = new byte[8 + headerBlockSize + 8192];

        BinaryPrimitives.WriteUInt32LittleEndian(raw, uint.MaxValue);
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(4), (uint)headerBlockSize);

        var header = raw.AsSpan(8, headerBlockSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(header[20..], width);
        BinaryPrimitives.WriteUInt32LittleEndian(header[24..], height);
        BinaryPrimitives.WriteUInt32LittleEndian(header[28..], headerSize);
        BinaryPrimitives.WriteUInt32LittleEndian(header[32..], (uint)screenshotPixels.Length);
        screenshotPixels.CopyTo(header[headerSize..]);
        return raw;
    }
}
