using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.GsDump.Oracle;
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
