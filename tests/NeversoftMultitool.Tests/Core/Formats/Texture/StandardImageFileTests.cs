using System.Buffers.Binary;
using System.IO.Compression;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Video;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

public sealed class StandardImageFileTests(TestPaths paths)
{
    [Fact]
    public void IndexedPng_PreservesPaletteTransparencyAndPixelOrder()
    {
        var result = StandardImageFile.Parse(CreateIndexedPng());
        Assert.True(result.Success, result.ErrorMessage);
        var image = Assert.Single(result.Textures);
        Assert.Equal((2, 1), (image.Width, image.Height));
        Assert.Equal(new byte[] { 255, 0, 0, 0, 0, 255, 0, 128 }, image.Pixels);
    }

    [Fact]
    public void IndexedBmp_HandlesPaletteAndBottomUpRows()
    {
        var result = StandardImageFile.Parse(CreateIndexedBmp());
        Assert.True(result.Success, result.ErrorMessage);
        var image = Assert.Single(result.Textures);
        Assert.Equal((2, 2), (image.Width, image.Height));
        Assert.Equal(new byte[]
        {
            255, 0, 0, 255, 0, 255, 0, 255,
            0, 255, 0, 255, 255, 0, 0, 255
        }, image.Pixels);
    }

    [Fact]
    public void StaticGif_PreservesPixelsAndTransparency()
    {
        var result = StandardImageFile.Parse(CreateStaticGif());
        Assert.True(result.Success, result.ErrorMessage);
        var image = Assert.Single(result.Textures);
        Assert.Equal((2, 1), (image.Width, image.Height));
        Assert.Equal("GIF", image.Name);
        Assert.Equal(0, image.Pixels![3]);
        Assert.Equal(new byte[] { 0, 255, 0, 255 }, image.Pixels[4..]);
    }

    [Fact]
    public void Gif_RejectsAnimationTruncationAndTrailingData()
    {
        var gif = CreateStaticGif();
        byte[] animated = [.. gif[..^1], .. gif[33..^1], 0x3B];
        var result = StandardImageFile.Parse(animated);
        Assert.False(result.Success);
        Assert.Contains("Animated GIF", result.ErrorMessage);
        Assert.False(StandardImageFile.Parse(gif[..^1]).Success);
        Assert.False(StandardImageFile.Parse(gif[..^3]).Success); // incomplete LZW sub-block
        Assert.False(StandardImageFile.Parse(gif[..38]).Success); // incomplete image descriptor
        Assert.False(StandardImageFile.Parse([.. gif, 0]).Success);
    }

    [Fact]
    public void Parse_RejectsBadPngCrcTruncationAndUnrelatedContent()
    {
        var png = CreateIndexedPng();
        png[29] ^= 1;
        Assert.False(StandardImageFile.Parse(png).Success);
        Assert.False(StandardImageFile.Parse(CreateIndexedPng()[..^1]).Success);
        Assert.False(StandardImageFile.Parse("GIF89a"u8.ToArray()).Success);
        Assert.False(StandardImageFile.Parse(CreateIndexedBmp()[..^1]).Success);
    }

    /// <summary>Retains the legacy decoder's complete pixels and independent mutable result storage.</summary>
    [Theory]
    [InlineData("PNG")]
    [InlineData("BMP")]
    [InlineData("GIF")]
    public void Parse_MatchesLegacyDecoderPixelsAndOwnsEachResult(string format)
    {
        var encoded = format switch
        {
            "PNG" => CreateIndexedPng(),
            "BMP" => CreateIndexedBmp(),
            "GIF" => CreateStaticGif(),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        using var expected = Image.Load<Rgba32>(new DecoderOptions { SkipMetadata = true, MaxFrames = 1 }, encoded);
        var expectedPixels = new byte[checked(expected.Width * expected.Height * 4)];
        expected.CopyPixelDataTo(expectedPixels);

        var parsed = StandardImageFile.Parse(encoded);
        Assert.True(parsed.Success, parsed.ErrorMessage);
        var image = Assert.Single(parsed.Textures);
        Assert.Equal((expected.Width, expected.Height), (image.Width, image.Height));
        Assert.Equal(format, image.Name);
        Assert.NotNull(image.Pixels);
        var pixels = image.Pixels;
        Assert.Equal(expectedPixels, pixels);
        var repeated = StandardImageFile.Parse(encoded);
        Assert.True(repeated.Success, repeated.ErrorMessage);
        var other = Assert.Single(repeated.Textures);
        Assert.NotSame(pixels, other.Pixels);
        encoded.AsSpan().Clear();
        Assert.Equal(expectedPixels, pixels);
        pixels[0] ^= 0xFF;
        Assert.Equal(expectedPixels, other.Pixels);
    }

    /// <summary>Rejects corrupt compressed PNG data after complete container validation.</summary>
    [Fact]
    public void Parse_RejectsMalformedPngCompressedData()
    {
        var encoded = CreateIndexedPng();
        // This fixture's IHDR, PLTE and tRNS place the IDAT chunk at byte 65.
        const int chunk = 65;
        var length = BinaryPrimitives.ReadInt32BigEndian(encoded.AsSpan(chunk));
        Assert.True(encoded.AsSpan(chunk + 4, 4).SequenceEqual("IDAT"u8));
        encoded[chunk + 8] = 0; // Invalid zlib header with an otherwise complete, CRC-valid PNG.
        BinaryPrimitives.WriteUInt32BigEndian(encoded.AsSpan(chunk + length + 8),
            Crc32.HashToUInt32(encoded.AsSpan(chunk + 4, length + 4)));
        AssertMalformedCodecRejected(encoded);
    }

    /// <summary>Rejects an invalid first GIF LZW code even when its container is complete.</summary>
    [Fact]
    public void Parse_RejectsGifInvalidFirstCode()
    {
        var encoded = CreateStaticGif();
        Assert.Equal(8, encoded[43]);
        Assert.Equal(5, encoded[44]);
        encoded[45] = 0xFF; // Invalid first LZW code; descriptor, sub-block extents and trailer remain intact.
        AssertMalformedCodecRejected(encoded);
    }

    /// <summary>Requires malformed-image rejection and its public category while preserving the borrowed source.</summary>
    /// <param name="encoded">Complete container bytes with independently corrupted compressed image data.</param>
    private static void AssertMalformedCodecRejected(byte[] encoded)
    {
        using var source = new ArchiveVideoAdmissionStream([0xCC, .. encoded], chunkBytes: 5);
        source.Position = 1;

        var parsed = StandardImageFile.Parse(source, TestContext.Current.CancellationToken);

        Assert.False(parsed.Success);
        Assert.Empty(parsed.Textures);
        const string prefix = "Invalid standard image: ";
        Assert.NotNull(parsed.ErrorMessage);
        Assert.StartsWith(prefix, parsed.ErrorMessage);
        Assert.True(parsed.ErrorMessage.Length > prefix.Length);
        Assert.Equal(1, source.Position);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.True(source.CanRead);
    }

    [Theory]
    [InlineData("icon.PNG", true)]
    [InlineData("texture.bmp", true)]
    [InlineData("splash.GIF", true)]
    [InlineData("image.png.ps2", false)]
    [InlineData("palette.pal", false)]
    public void CandidateNames_RequireStandardFinalExtension(string name, bool expected)
    {
        Assert.Equal(expected, StandardImageFile.IsCandidateFileName(name));
    }

    [Fact]
    public void OutputNames_PreserveFoldersContainerIdentityAndSourceSuffix()
    {
        var root = Path.Combine(Path.GetTempPath(), "StandardImageOutput");
        Assert.Equal(Path.Combine(root, "game.jar", "res.raw", "resource_017.png"),
            StandardImagePaths.GetOutputPath(root, "C:/games/game.jar::res.raw::resource_017.png"));
        Assert.Equal(Path.Combine(root, "textures", "sky.bmp.png"),
            StandardImagePaths.GetOutputPath(root, "textures/sky.bmp"));
        Assert.Equal(Path.Combine(root, "splashes", "logo.gif.png"),
            StandardImagePaths.GetOutputPath(root, "splashes/logo.gif"));
        Assert.Throws<InvalidDataException>(() => StandardImagePaths.GetOutputPath(root, "../escape.png"));
    }

    [Fact]
    public void ImportedNgage_StaticGifsMatchIndependentRgbaHashes()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var variant = catalog.RootElement.GetProperty("variants").EnumerateArray().Single(item =>
            item.GetProperty("status").GetString() == "imported" &&
            item.GetProperty("title").GetProperty("platform").GetString() == "N-Gage");
        var directory = Path.Combine(root, variant.GetProperty("outputPath").GetString()!);
        var package = Directory.GetFiles(directory, "game_data.dz", SearchOption.AllDirectories).Single();
        using var archive = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(archive);
        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Activision_Splash.gif"] = "7b7840d0b6683b7d12026cf6e94ebd97596ba5cb44ebe396186836f486b6bcb4",
            ["i3d_Splash.gif"] = "3625f7824a95b06b71d1729eb47ae4bb02da85c59a1c3c586e69186855b4b146",
            ["neversoft_splash.gif"] = "1e8584c6f4426940109938ec16de497a817a983e064f05f1257b3fa75303932e",
            ["Nokia_Splash.gif"] = "670a0d22eee2d8a4ca4945cd22f98da498eb5b5e47a2c116043dbc60dee01c0a"
        };
        var entries = archive.Entries.Where(entry => entry.Name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.Equal(4, entries.Length);
        foreach (var entry in entries)
        {
            var parsed = StandardImageFile.Parse(archive.ReadEntry(entry));
            Assert.True(parsed.Success, entry.FullName + ": " + parsed.ErrorMessage);
            var image = Assert.Single(parsed.Textures);
            Assert.Equal((176, 208), (image.Width, image.Height));
            Assert.Equal(expected[entry.Name], Convert.ToHexStringLower(SHA256.HashData(image.Pixels!)));
        }
    }

    internal static byte[] CreateStaticGif()
    {
        return Convert.FromBase64String(
            "R0lGODlhAgABAIEAAP8AAAD/AAAAAAAAACH5BAEAAAAALAAAAAACAAEAAAgFAAEECAgAOw==");
    }

    [Fact]
    public void ImportedJ2me_AllStandardImagesDecodeThroughNestedFilesystem()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var imageCount = 0;
        var pngCount = 0;
        var bmpCount = 0;
        foreach (var variant in catalog.RootElement.GetProperty("variants").EnumerateArray())
        {
            if (variant.GetProperty("status").GetString() != "imported" ||
                variant.GetProperty("title").GetProperty("platform").GetString() != "J2ME")
            {
                continue;
            }

            var jarPath = MobileCorpus.PackageIn(Path.Combine(root, variant.GetProperty("outputPath").GetString()!));
            using var archive = ArchiveFileSystem.TryOpen(jarPath);
            Assert.NotNull(archive);
            Visit(archive);
        }

        Assert.True(pngCount > 0 && bmpCount > 0);
        Assert.Equal(pngCount + bmpCount, imageCount);

        void Visit(IArchiveFileSystem archive)
        {
            foreach (var entry in archive.Entries)
            {
                if (StandardImageFile.IsCandidateFileName(entry.Name))
                {
                    var result = StandardImageFile.Parse(archive.ReadEntry(entry));
                    Assert.True(result.Success, $"{archive.DisplayPath}::{entry.FullName}: {result.ErrorMessage}");
                    var texture = Assert.Single(result.Textures);
                    Assert.Equal(texture.Width * texture.Height * 4, texture.Pixels!.Length);
                    imageCount++;
                    if (texture.Name == "PNG")
                    {
                        pngCount++;
                    }

                    if (texture.Name == "BMP")
                    {
                        bmpCount++;
                    }
                }
                else
                {
                    using var nested = archive.TryOpenNested(entry);
                    if (nested != null)
                    {
                        Visit(nested);
                    }
                }
            }
        }
    }

    /// <summary>Real decoding keeps the borrowed offset and owner while handling short source reads.</summary>
    [Theory]
    [InlineData("PNG", true)]
    [InlineData("BMP", true)]
    [InlineData("GIF", true)]
    [InlineData("PNG", false)]
    [InlineData("BMP", false)]
    [InlineData("GIF", false)]
    public void ParseInput_PreservesBorrowedCursorAndOwnedPixels(string format, bool seekable)
    {
        var encoded = format switch
        {
            "PNG" => CreateIndexedPng(),
            "BMP" => CreateIndexedBmp(),
            "GIF" => CreateStaticGif(),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        var expected = Assert.Single(StandardImageFile.Parse(encoded).Textures);
        byte[] original = seekable ? [0xCC, .. encoded] : [.. encoded];
        using var source = new ArchiveVideoAdmissionStream(original, seekable: seekable,
            lengthKnown: seekable, chunkBytes: 7);
        if (seekable)
        {
            source.Position = 1;
        }

        var result = StandardImageFile.ParseInput(source, TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        var actual = Assert.Single(result.Textures);
        Assert.Equal((expected.Width, expected.Height, format), (actual.Width, actual.Height, actual.Name));
        Assert.Equal(expected.Pixels, actual.Pixels);
        if (seekable)
        {
            Assert.Equal(1, source.Position);
        }
        Assert.Equal(0, source.DisposeAttempts);
        Assert.True(source.CanRead);
        original.AsSpan().Clear();
        Assert.Equal(expected.Pixels, actual.Pixels);
    }

    /// <summary>Pre-canceled and newly canceled reads preserve the exact token, cursor and caller-owned source.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public void ParseInput_CancellationRemainsObservable(bool cancelDuringRead, bool seekable)
    {
        using var cancellation = new CancellationTokenSource();
        using var source = new ArchiveVideoAdmissionStream([0xCC, .. CreateIndexedPng()],
            seekable: seekable, lengthKnown: seekable)
        {
            AfterFirstRead = cancelDuringRead ? cancellation.Cancel : null
        };
        if (seekable)
        {
            source.Position = 1;
        }
        if (!cancelDuringRead)
        {
            cancellation.Cancel();
        }

        var error = Assert.ThrowsAny<OperationCanceledException>(() => StandardImageFile.ParseInput(source, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
        if (seekable)
        {
            Assert.Equal(1, source.Position);
        }
        Assert.Equal(0, source.DisposeAttempts);
        Assert.Equal(cancelDuringRead, source.ReadAttempts > 0);
    }

    /// <summary>Oversized encoded input is rejected from its extent without reading or allocating the virtual body.</summary>
    [Fact]
    public void ParseStream_RejectsEncodedLimitBeforeAnyRead()
    {
        using var source = new ArchiveVideoAdmissionStream(CreateIndexedPng(),
            length: (long)StandardImageFile.MaximumEncodedBytes + 1) { ReadBudget = 0 };

        var result = StandardImageFile.Parse(source, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("Image exceeds the 64 MiB encoded-size limit.", result.ErrorMessage);
        Assert.Equal(0, source.ReadAttempts);
        Assert.Equal(0, source.Position);
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>Forward capture overflow stays a per-image failure without allocating its virtual encoded body.</summary>
    [Fact]
    public void ParseInput_ForwardOverflowReturnsPolicyFailureAndKeepsSourceBorrowed()
    {
        using var source = new ArchiveVideoAdmissionStream(CreateIndexedPng(),
            length: (long)StandardImageFile.MaximumEncodedBytes + 1, seekable: false, lengthKnown: false);

        var result = StandardImageFile.ParseInput(source, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("Image exceeds the 64 MiB encoded-size limit.", result.ErrorMessage);
        Assert.Equal((long)StandardImageFile.MaximumEncodedBytes + 1, source.BytesRead);
        Assert.InRange(source.MaximumRequestedBytes, 1, 64 * 1024);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.True(source.CanRead);
    }

    /// <summary>The streamed route keeps the strict malformed-container gates ahead of native pixel decoding.</summary>
    [Theory]
    [InlineData("PNG-CRC", "CRC")]
    [InlineData("PNG-truncated", "PNG")]
    [InlineData("BMP-bounds", "BMP file or pixel bounds")]
    [InlineData("GIF-animated", "Animated GIF")]
    [InlineData("GIF-trailing", "GIF must contain one image")]
    public void ParseStream_PreservesStrictContainerRejection(string variant, string diagnostic)
    {
        var encoded = variant switch
        {
            "PNG-CRC" or "PNG-truncated" => CreateIndexedPng(),
            "BMP-bounds" => CreateIndexedBmp(),
            "GIF-animated" or "GIF-trailing" => CreateStaticGif(),
            _ => throw new ArgumentOutOfRangeException(nameof(variant))
        };
        switch (variant)
        {
            case "PNG-CRC": encoded[29] ^= 1; break;
            case "PNG-truncated": encoded = encoded[..^1]; break;
            case "BMP-bounds": BinaryPrimitives.WriteUInt32LittleEndian(encoded.AsSpan(10), (uint)encoded.Length); break;
            case "GIF-animated": encoded = [.. encoded[..^1], .. encoded[33..^1], 0x3B]; break;
            case "GIF-trailing": encoded = [.. encoded, 0]; break;
            default: throw new ArgumentOutOfRangeException(nameof(variant));
        }
        using var source = new ArchiveVideoAdmissionStream([0xCC, .. encoded], chunkBytes: 5);
        source.Position = 1;

        var result = StandardImageFile.Parse(source, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Contains(diagnostic, result.ErrorMessage);
        Assert.Equal(1, source.Position);
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>Header dimensions over the pixel limit retain the policy diagnostic before pixel decoding.</summary>
    [Fact]
    public void ParseStream_RejectsOversizedDimensionsAndRestoresBorrowedOrigin()
    {
        var encoded = CreateIndexedPng();
        BinaryPrimitives.WriteUInt32BigEndian(encoded.AsSpan(16), 4097);
        BinaryPrimitives.WriteUInt32BigEndian(encoded.AsSpan(20), 4096);
        BinaryPrimitives.WriteUInt32BigEndian(encoded.AsSpan(29), Crc32.HashToUInt32(encoded.AsSpan(12, 17)));
        using var source = new ArchiveVideoAdmissionStream([0xCC, .. encoded], chunkBytes: 5);
        source.Position = 1;

        var result = StandardImageFile.Parse(source, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal("Image dimensions exceed the 16 megapixel limit.", result.ErrorMessage);
        Assert.Equal(1, source.Position);
        Assert.Equal(0, source.DisposeAttempts);
        Assert.True(source.CanRead);
    }

    /// <summary>Source I/O failures preserve their identity instead of becoming an invalid-image result.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ParseInput_PreservesSourceFailureAndBorrowedLifetime(bool seekable)
    {
        var failure = new IOException("Original image source failed.");
        using var source = new ArchiveVideoAdmissionStream([0xCC, .. CreateIndexedPng()],
            seekable: seekable, lengthKnown: seekable) { ReadFailure = failure };
        if (seekable)
        {
            source.Position = 1;
        }

        Assert.Same(failure, Assert.Throws<IOException>(() => StandardImageFile.ParseInput(source, TestContext.Current.CancellationToken)));
        if (seekable)
        {
            Assert.Equal(1, source.Position);
        }
        Assert.Equal(0, source.DisposeAttempts);
    }

    /// <summary>A source-origin NotSupportedException cannot be mistaken for Shared's encoded-limit marker.</summary>
    [Fact]
    public void ParseInput_PreservesForwardSourceNotSupportedFailure()
    {
        var failure = new NotSupportedException("Original source read is unsupported.");
        using var source = new ArchiveVideoAdmissionStream(CreateIndexedPng(), seekable: false, lengthKnown: false)
        {
            AfterFirstRead = () => throw failure
        };

        Assert.Same(failure, Assert.Throws<NotSupportedException>(() => StandardImageFile.ParseInput(source, TestContext.Current.CancellationToken)));
        Assert.Equal(0, source.DisposeAttempts);
        Assert.True(source.CanRead);
    }

    internal static byte[] CreateIndexedPng()
    {
        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);
        Chunk("IHDR"u8, [0, 0, 0, 2, 0, 0, 0, 1, 1, 3, 0, 0, 0]);
        Chunk("PLTE"u8, [255, 0, 0, 0, 255, 0]);
        Chunk("tRNS"u8, [0, 128]);
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.SmallestSize, true))
        {
            zlib.Write([0, 0x40]);
        }

        Chunk("IDAT"u8, compressed.ToArray());
        Chunk("IEND"u8, []);
        return output.ToArray();

        void Chunk(ReadOnlySpan<byte> type, ReadOnlySpan<byte> bytes)
        {
            Span<byte> value = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(value, bytes.Length);
            output.Write(value);
            output.Write(type);
            output.Write(bytes);
            var crc = new Crc32();
            crc.Append(type);
            crc.Append(bytes);
            BinaryPrimitives.WriteUInt32BigEndian(value, crc.GetCurrentHashAsUInt32());
            output.Write(value);
        }
    }

    internal static byte[] CreateIndexedBmp()
    {
        var bytes = new byte[70];
        "BM"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), 70);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(10), 62);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(14), 40);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), 2);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(26), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(34), 8);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(46), 2);
        new byte[] { 0, 0, 255, 0, 0, 255, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0 }.CopyTo(bytes, 54);
        return bytes;
    }
}
