using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Rle;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Media.IO;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Verifies portable bitmap conversion pixels, source preservation, cursor ownership, and cancellation.</summary>
public sealed class BitmapConversionTests
{
    /// <summary>Cancellation adaptation preserves diagnostics and the same real snapshot owner while changing only a legacy token.</summary>
    /// <param name="matchingToken">Whether the original cancellation already uses the admitted token.</param>
    /// <returns>Completion after cached retirement has closed the actual owned snapshot.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreserveCancellation_KeepsOriginalMarkersAndCachedSnapshotOwner(bool matchingToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        using var encoded = new MemoryStream(new byte[] { 23 }, writable: false);
        using var snapshot = SeekableInputSnapshot.Create(encoded, 1, TestContext.Current.CancellationToken);
        var snapshotStream = snapshot.Stream;
        var original = new OperationCanceledException(matchingToken ? cancellation.Token : CancellationToken.None);
        var cleanup = new IOException("Existing snapshot cleanup diagnostic.");
        original.Data["SeekableInputSnapshot.InputRetirement"] = snapshot;
        original.Data["SeekableInputSnapshot.InputCleanupFailure"] = cleanup;
        var owner = Assert.IsAssignableFrom<IAsyncDisposable>(BitmapConversion.GetRetirement(original));

        var adapted = BitmapConversion.PreserveCancellation(original, cancellation.Token);

        Assert.Equal(cancellation.Token, adapted.CancellationToken);
        if (matchingToken)
        {
            Assert.Same(original, adapted);
        }
        else
        {
            Assert.NotSame(original, adapted);
            Assert.Same(original, adapted.InnerException);
        }
        Assert.Same(snapshot, adapted.Data["SeekableInputSnapshot.InputRetirement"]);
        Assert.Same(cleanup, adapted.Data["SeekableInputSnapshot.InputCleanupFailure"]);
        Assert.Same(owner, BitmapConversion.GetRetirement(adapted));
        Assert.True(snapshotStream.CanRead);
        await owner.DisposeAsync();
        await owner.DisposeAsync();
        Assert.False(snapshotStream.CanRead);
    }

    /// <summary>An explicit BMR width determines the pixel layout, and successful conversion creates its output directory.</summary>
    [Fact]
    public void Execute_BmrWidthOverride_WritesExpectedPixelsAndCreatesOutputDirectory()
    {
        using var scratch = new ScratchDirectory();
        var output = Path.Combine(scratch.Path, "nested", "bitmap.png");
        var data = BuildBmr();
        using var input = new ObservedReadStream(data);
        var source = new ObservedSource("colors.BMR", () => input);

        var result = BitmapConversion.Execute(source, 2, output, TestContext.Current.CancellationToken);

        Assert.True(result.Decoded.Success, result.Decoded.ErrorMessage);
        Assert.False(result.Decoded.WidthAutoDetected);
        Assert.Equal((2, 2), (result.Decoded.Width, result.Decoded.Height));
        Assert.Equal(new byte[] { 248, 0, 0, 0, 248, 0, 0, 0, 248, 248, 248, 248 },
            result.Decoded.RgbPixels);
        Assert.Equal(1, result.LevelsWritten);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(TestContext.Current.CancellationToken, source.OpenToken);
        Assert.True(input.Disposed);
        using var png = Image.Load<Rgb24>(output);
        Assert.Equal((2, 2), (png.Width, png.Height));
        Assert.Equal(new Rgb24(248, 0, 0), png[0, 0]);
        Assert.Equal(new Rgb24(0, 248, 0), png[1, 0]);
        Assert.Equal(new Rgb24(0, 0, 248), png[0, 1]);
        Assert.Equal(new Rgb24(248, 248, 248), png[1, 1]);
        Assert.Equal(output, Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(output)!)));
    }

    /// <summary>A self-described TGA ignores the BMR width override and preserves both partial alpha values in its PNG.</summary>
    [Fact]
    public void Execute_TgaPreservesAlphaAndIgnoresWidthOverride()
    {
        using var scratch = new ScratchDirectory();
        var output = Path.Combine(scratch.Path, "converted", "alpha.png");
        using var input = new ObservedReadStream(BuildTga());
        var source = new ObservedSource("alpha.tga", () => input);

        var result = BitmapConversion.Execute(source, 99, output, TestContext.Current.CancellationToken);

        Assert.True(result.Decoded.Success, result.Decoded.ErrorMessage);
        Assert.Equal((2, 1), (result.Decoded.Width, result.Decoded.Height));
        Assert.Equal(new byte[] { 17, 34, 51, 32, 68, 85, 102, 160 }, result.Decoded.RgbaPixels);
        Assert.Equal(1, result.LevelsWritten);
        Assert.True(input.Disposed);
        using var png = Image.Load<Rgba32>(output);
        Assert.Equal((2, 1), (png.Width, png.Height));
        Assert.Equal(new Rgba32(17, 34, 51, 32), png[0, 0]);
        Assert.Equal(new Rgba32(68, 85, 102, 160), png[1, 0]);
    }

    /// <summary>An equivalent in-place output path preserves the authored PNG bytes, including non-default metadata.</summary>
    [Fact]
    public void Execute_InPlacePng_PreservesOriginalEncodedBytes()
    {
        using var scratch = new ScratchDirectory();
        var path = Path.Combine(scratch.Path, "original.png");
        using (var original = new Image<Rgba32>(1, 1, new Rgba32(17, 34, 51, 128)))
        {
            // A pixel-only rewrite loses these authored resolution values.
            original.Metadata.HorizontalResolution = 137;
            original.Metadata.VerticalResolution = 151;
            original.SaveAsPng(path);
        }

        var bytes = File.ReadAllBytes(path);
        var source = new FileSystemAssetSource(path);
        var equivalentPath = Path.Combine(scratch.Path, ".", "original.png");

        var result = BitmapConversion.Execute(source, null, equivalentPath,
            TestContext.Current.CancellationToken);

        Assert.True(result.Decoded.Success, result.Decoded.ErrorMessage);
        Assert.Equal(new byte[] { 17, 34, 51, 128 }, result.Decoded.RgbaPixels);
        Assert.Equal(1, result.LevelsWritten);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(path, Assert.Single(Directory.EnumerateFiles(scratch.Path)));
    }

    /// <summary>A malformed bitmap returns a decode failure, releases its cursor, and creates no output directory.</summary>
    [Fact]
    public void Execute_MalformedInput_ReportsFailureWithoutCreatingOutput()
    {
        using var scratch = new ScratchDirectory();
        var directory = Path.Combine(scratch.Path, "not-created");
        var output = Path.Combine(directory, "broken.png");
        using var input = new ObservedReadStream("NOPE"u8.ToArray());
        var source = new ObservedSource("broken.rle", () => input);

        var result = BitmapConversion.Execute(source, 2, output, TestContext.Current.CancellationToken);

        Assert.False(result.Decoded.Success);
        Assert.NotNull(result.Decoded.ErrorMessage);
        Assert.Equal(0, result.LevelsWritten);
        Assert.True(input.Disposed);
        Assert.False(File.Exists(output));
        Assert.False(Directory.Exists(directory));
    }

    /// <summary>Both the conversion and scanner read entry points reject an already-cancelled token before opening the source.</summary>
    /// <param name="convert">True exercises conversion; false exercises the scanner's byte-reading entry point.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCancelled_DoesNotOpenSourceOrCreateOutput(bool convert)
    {
        using var scratch = new ScratchDirectory();
        var directory = Path.Combine(scratch.Path, "not-created");
        var output = Path.Combine(directory, "cancelled.png");
        var source = new ObservedSource("cancelled.tga", () =>
            throw new InvalidOperationException("A cancelled operation opened the source."));
        var token = new CancellationToken(true);

        var exception = Assert.Throws<OperationCanceledException>(() =>
        {
            if (convert)
            {
                BitmapConversion.Execute(source, null, output, token);
            }
            else
            {
                BitmapConversion.ReadBytes(source, token);
            }
        });

        Assert.Equal(token, exception.CancellationToken);
        Assert.Equal(0, source.OpenCount);
        Assert.False(File.Exists(output));
        Assert.False(Directory.Exists(directory));
    }

    /// <summary>Cancellation raised by a source read propagates with its token, disposes the cursor, and prevents output.</summary>
    /// <param name="convert">True exercises conversion; false exercises the scanner's byte-reading entry point.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CancellationDuringRead_PropagatesDisposesStreamAndLeavesNoOutput(bool convert)
    {
        using var scratch = new ScratchDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var directory = Path.Combine(scratch.Path, "not-created");
        var output = Path.Combine(directory, "cancelled.png");
        using var input = new ObservedReadStream(BuildTga(), cancellation.Cancel);
        var source = new ObservedSource("cancelled.tga", () => input);

        var exception = Assert.Throws<OperationCanceledException>(() =>
        {
            if (convert)
            {
                BitmapConversion.Execute(source, null, output, cancellation.Token);
            }
            else
            {
                BitmapConversion.ReadBytes(source, cancellation.Token);
            }
        });

        Assert.Equal(cancellation.Token, exception.CancellationToken);
        Assert.Equal(1, source.OpenCount);
        Assert.Equal(cancellation.Token, source.OpenToken);
        Assert.True(input.ReadCount > 0);
        Assert.True(input.Disposed);
        Assert.False(File.Exists(output));
        Assert.False(Directory.Exists(directory));
    }

    /// <summary>Ordinary conversion uses one bounded original cursor and returns the same real pixels for both source capabilities.</summary>
    /// <param name="name">The original filename selecting PNG, JPEG or GIF.</param>
    /// <param name="seekable">Whether the synthetic archive-style source reports its extent.</param>
    [Theory]
    [InlineData("colors.png", false)]
    [InlineData("colors.png", true)]
    [InlineData("colors.jpg", false)]
    [InlineData("colors.jpg", true)]
    [InlineData("colors.jpeg", false)]
    [InlineData("colors.jpeg", true)]
    [InlineData("colors.gif", false)]
    [InlineData("colors.gif", true)]
    public void Execute_StandardImagesPreservePixelsAndOwnOnlyTheirCursor(string name, bool seekable)
    {
        using var scratch = new ScratchDirectory();
        var encoded = EncodeStandardImage(name);
        var unchanged = encoded.ToArray();
        var legacy = BitmapFile.Convert(encoded, name);
        var input = new BinkProbeTestStream(encoded, encoded.Length, maximumRead: 17, seekable: seekable);
        using var source = new WavePassThroughTestSource(name, () => input);
        var output = Path.Combine(scratch.Path, "converted", name + ".png");

        var actual = BitmapConversion.Execute(source, 99, output, TestContext.Current.CancellationToken);

        Assert.True(actual.Decoded.Success, actual.Decoded.ErrorMessage);
        Assert.Equal((2, 1), (actual.Decoded.Width, actual.Decoded.Height));
        Assert.Equal(legacy.RgbaPixels, actual.Decoded.RgbaPixels);
        Assert.Equal(1, actual.LevelsWritten);
        Assert.Equal(1, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.True(input.Closed);
        Assert.Equal(1, input.DisposeCount);
        Assert.Equal(encoded.Length, input.BytesRead);
        Assert.InRange(input.MaximumRequested, 1, 64 * 1024);
        Assert.Equal(unchanged, encoded);
        using var png = Image.Load<Rgba32>(output);
        var pixels = new byte[8];
        png.CopyPixelDataTo(pixels);
        Assert.Equal(actual.Decoded.RgbaPixels, pixels);
        if (name.EndsWith(".png", StringComparison.Ordinal))
        {
            Assert.Equal(new byte[] { 17, 34, 51, 32, 68, 85, 102, 160 }, pixels);
        }
    }

    /// <summary>Image work starts only after source close and borrows a stable snapshot which retires before return.</summary>
    [Fact]
    public void ReadStandardInput_ClosesOriginalBeforeCodecAndRetiresSnapshot()
    {
        var encoded = EncodeStandardImage("colors.png");
        var input = new ObservedReadStream(encoded, afterClose: () => Array.Clear(encoded));
        var source = new ObservedSource("colors.png", () => input);
        Stream? borrowed = null;

        var actual = BitmapConversion.ReadStandardInput(source, snapshot =>
        {
            Assert.True(input.Disposed);
            Assert.True(snapshot.CanRead);
            Assert.Equal(encoded.Length, snapshot.Length);
            borrowed = snapshot;
            return BitmapFile.ConvertStandard(snapshot, "colors.png", TestContext.Current.CancellationToken);
        }, TestContext.Current.CancellationToken);

        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(new byte[] { 17, 34, 51, 32, 68, 85, 102, 160 }, actual.RgbaPixels);
        Assert.Equal(1, source.OpenCount);
        Assert.NotNull(borrowed);
        Assert.False(borrowed.CanRead);
        Assert.All(encoded, value => Assert.Equal((byte)0, value));
    }

    /// <summary>Late original-input faults precede valid or malformed codec classification for seekable and forward-only sources.</summary>
    /// <param name="validPrefix">Whether the beginning contains a valid PNG which a prefix-only decode could accept.</param>
    /// <param name="seekable">Whether the source reports its extent.</param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Execute_CompleteSourceFaultPrecedesCodecResult(bool validPrefix, bool seekable)
    {
        using var scratch = new ScratchDirectory();
        var expected = new IOException("Original suffix read failure.");
        var prefix = validPrefix ? EncodeStandardImage("colors.png") : "NOPE"u8.ToArray();
        var input = new BinkProbeTestStream(prefix, 8192, maximumRead: 128, seekable: seekable)
        {
            ReadFailure = expected,
            FailAfterBytes = 6144
        };
        using var source = new WavePassThroughTestSource("colors.png", () => input);
        var directory = Path.Combine(scratch.Path, "not-created");

        var actual = Assert.Throws<IOException>(() => BitmapConversion.Execute(source, null,
            Path.Combine(directory, "colors.png"), TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.True(input.ReadFailureRaised);
        Assert.Equal(6144, input.BytesRead);
        Assert.True(input.Closed);
        Assert.Equal(1, input.DisposeCount);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(directory));
    }

    /// <summary>An original source-close fault wins before malformed-image classification and before destination creation.</summary>
    /// <param name="readAlsoFails">Whether a source read also failed, preserving the original using-close precedence.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Execute_OriginalCloseFaultPrecedesCodecAndKeepsPreparationDiagnostic(bool readAlsoFails)
    {
        using var scratch = new ScratchDirectory();
        var expected = new IOException("Original source close failure.");
        var readFailure = new IOException("Original source read failure.");
        var input = new BinkProbeTestStream("NOPE"u8.ToArray(), 4)
        {
            CloseFailure = expected,
            ReadFailure = readAlsoFails ? readFailure : null,
            FailAfterBytes = readAlsoFails ? 0 : long.MaxValue
        };
        using var source = new WavePassThroughTestSource("broken.png", () => input);
        var directory = Path.Combine(scratch.Path, "not-created");

        var actual = Assert.Throws<IOException>(() => BitmapConversion.Execute(source, null,
            Path.Combine(directory, "broken.png"), TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(1, input.DisposeCount);
        Assert.False(source.Disposed);
        Assert.False(Directory.Exists(directory));
        if (readAlsoFails)
        {
            Assert.Same(readFailure, actual.Data["BitmapConversion.InputPreparationFailure"]);
        }
    }

    /// <summary>A source-close primary retains an existing preparation retirement receipt and its actual Shared owner.</summary>
    /// <remarks>This checks receipt propagation, not a physical temporary-file disposal fault.</remarks>
    [Fact]
    public void Execute_CloseFailureRetainsExistingSnapshotRetirementReceipt()
    {
        using var scratch = new ScratchDirectory();
        using var retainedBytes = new MemoryStream(new byte[] { 23 }, writable: false);
        using var retainedOwner = SeekableInputSnapshot.Create(retainedBytes, 1, TestContext.Current.CancellationToken);
        var cleanup = new IOException("Existing preparation cleanup receipt.");
        var preparation = new IOException("Original preparation failure carrying retirement ownership.");
        preparation.Data["SeekableInputSnapshot.InputCleanupFailure"] = cleanup;
        preparation.Data["SeekableInputSnapshot.InputRetirement"] = retainedOwner;
        var expected = new IOException("Original source close failure.");
        var input = new BinkProbeTestStream("NOPE"u8.ToArray(), 4)
        {
            ReadFailure = preparation,
            FailAfterBytes = 0,
            CloseFailure = expected
        };
        using var source = new WavePassThroughTestSource("broken.png", () => input);

        var actual = Assert.Throws<IOException>(() => BitmapConversion.Execute(source, null,
            Path.Combine(scratch.Path, "not-created", "broken.png"), TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Same(preparation, actual.Data["BitmapConversion.InputPreparationFailure"]);
        Assert.Same(cleanup, actual.Data["SeekableInputSnapshot.InputCleanupFailure"]);
        Assert.Same(retainedOwner, actual.Data["SeekableInputSnapshot.InputRetirement"]);
        Assert.True(retainedOwner.Stream.CanRead);
        Assert.Equal(1, input.DisposeCount);
        Assert.False(Directory.Exists(Path.Combine(scratch.Path, "not-created")));
    }

    /// <summary>An unreadable source retains the original argument diagnostic before codec or snapshot preparation.</summary>
    [Fact]
    public void Decode_UnreadableSourceRetainsOriginalReadabilityGuard()
    {
        var input = new BinkProbeTestStream([], 0);
        input.Dispose();
        using var source = new WavePassThroughTestSource("empty.png", () => input);

        var actual = Assert.Throws<ArgumentException>(() => BitmapConversion.Decode(source, "empty.png", null,
            TestContext.Current.CancellationToken));

        Assert.Equal("input", actual.ParamName);
        var expected = Assert.Throws<ArgumentException>(() => SourceFileRead.ReadToEndBytes(input, Array.MaxLength,
            TestContext.Current.CancellationToken));
        Assert.Equal(expected.Message, actual.Message);
        Assert.Equal(0, input.MaximumRequested);
        Assert.Equal(1, input.DisposeCount);
        Assert.Equal(1, source.Opens);
    }

    /// <summary>Seekable truncation and excess bytes are rejected against the captured extent before malformed-image classification.</summary>
    /// <param name="actualLength">The bytes really supplied independently of the declared thirty-two byte extent.</param>
    [Theory]
    [InlineData(16)]
    [InlineData(33)]
    public void Decode_SeekableExtentMismatchRetainsOriginalErrorPolicy(int actualLength)
    {
        var input = new BinkProbeTestStream("NOPE"u8.ToArray(), 32, actualLength, maximumRead: 7);
        using var source = new WavePassThroughTestSource("broken.png", () => input);

        var actual = Assert.ThrowsAny<IOException>(() => BitmapConversion.Decode(source, "broken.png", null,
            TestContext.Current.CancellationToken));

        if (actualLength < 32)
        {
            Assert.IsType<EndOfStreamException>(actual);
            Assert.Equal("The encoded source was truncated while reading.", actual.Message);
        }
        else
        {
            Assert.Equal("The encoded source changed length while reading.", actual.Message);
        }
        Assert.Equal(actualLength, input.BytesRead);
        Assert.Equal(1, input.DisposeCount);
        Assert.False(source.Disposed);
    }

    /// <summary>A changed reported extent at actual EOF still fails before decoder work.</summary>
    [Fact]
    public void Decode_ChangedReportedLengthRetainsOriginalErrorPolicy()
    {
        var input = new BinkProbeTestStream("NOPE"u8.ToArray(), 32);
        input.AfterRead = read =>
        {
            if (read > 0)
            {
                input.ReportedLength = 33;
            }
        };
        using var source = new WavePassThroughTestSource("broken.png", () => input);

        var actual = Assert.Throws<IOException>(() => BitmapConversion.Decode(source, "broken.png", null,
            TestContext.Current.CancellationToken));

        Assert.Equal("The encoded source changed length while reading.", actual.Message);
        Assert.Equal(32, input.BytesRead);
        Assert.Equal(1, input.DisposeCount);
    }

    /// <summary>An over-array-limit declared input is rejected without reading or materializing its sparse payload.</summary>
    [Fact]
    public void Decode_ArrayLimitRejectsSparseExtentBeforeReads()
    {
        var input = new BinkProbeTestStream([], (long)Array.MaxLength + 1, actualLength: 0);
        using var source = new WavePassThroughTestSource("large.png", () => input);

        var actual = Assert.Throws<NotSupportedException>(() => BitmapConversion.Decode(source, "large.png", null,
            TestContext.Current.CancellationToken));

        Assert.Equal("The encoded source exceeds the input byte budget.", actual.Message);
        Assert.Equal(0, input.BytesRead);
        Assert.Equal(0, input.MaximumRequested);
        Assert.Equal(1, input.DisposeCount);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>Cancellation during snapshot copying preserves the job token and closes only the owned original cursor.</summary>
    /// <param name="seekable">Whether the source exposes its extent.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Decode_CopyCancellationClosesOriginalCursor(bool seekable)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var encoded = EncodeStandardImage("colors.png");
        var input = new BinkProbeTestStream(encoded, encoded.Length, seekable: seekable)
        {
            AfterRead = _ => cancellation.Cancel()
        };
        using var source = new WavePassThroughTestSource("colors.png", () => input);

        var actual = Assert.ThrowsAny<OperationCanceledException>(() =>
            BitmapConversion.Decode(source, "colors.png", null, cancellation.Token));

        Assert.Equal(cancellation.Token, actual.CancellationToken);
        Assert.True(input.BytesRead > 0);
        Assert.Equal(1, input.DisposeCount);
        Assert.False(source.Disposed);
        Assert.Equal(0, source.Reads);
    }

    /// <summary>A pre-canceled ordinary request creates neither source cursor nor image work.</summary>
    [Fact]
    public void Decode_PreCanceledStandardRequestDoesNotOpenSource()
    {
        using var source = new WavePassThroughTestSource("colors.png", () =>
            throw new InvalidOperationException("A canceled image request opened its original source."));
        var token = new CancellationToken(canceled: true);

        var actual = Assert.Throws<OperationCanceledException>(() =>
            BitmapConversion.Decode(source, "colors.png", null, token));

        Assert.Equal(token, actual.CancellationToken);
        Assert.Equal(0, source.Opens);
        Assert.False(source.Disposed);
    }

    /// <summary>Callback failure retains its identity after the completed snapshot and original cursor have retired.</summary>
    [Fact]
    public void ReadStandardInput_CallbackFailureRetiresOwnedInputs()
    {
        var encoded = EncodeStandardImage("colors.png");
        var input = new BinkProbeTestStream(encoded, encoded.Length);
        using var source = new WavePassThroughTestSource("colors.png", () => input);
        var expected = new InvalidDataException("Original image callback failure.");
        Stream? borrowed = null;

        var actual = Assert.Throws<InvalidDataException>(() => BitmapConversion.ReadStandardInput<RleConversionResult>(source,
            snapshot =>
            {
                Assert.True(input.Closed);
                borrowed = snapshot;
                throw expected;
            }, TestContext.Current.CancellationToken));

        Assert.Same(expected, actual);
        Assert.Equal(1, input.DisposeCount);
        Assert.NotNull(borrowed);
        Assert.False(borrowed.CanRead);
        Assert.False(source.Disposed);
    }

    /// <summary>Encodes two independently specified partially transparent pixels for actual PNG, JPEG and GIF behavior tests.</summary>
    /// <param name="name">The extension choosing the fixture's existing ImageSharp encoder.</param>
    /// <returns>Owned encoded bytes; PNG carries authored resolution metadata as well as exact RGBA pixels.</returns>
    private static byte[] EncodeStandardImage(string name)
    {
        using var image = Image.LoadPixelData<Rgba32>(new byte[] { 17, 34, 51, 32, 68, 85, 102, 160 }, 2, 1);
        image.Metadata.HorizontalResolution = 137;
        image.Metadata.VerticalResolution = 151;
        using var output = new MemoryStream();
        if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            image.SaveAsPng(output);
        }
        else if (name.EndsWith(".gif", StringComparison.OrdinalIgnoreCase))
        {
            image.SaveAsGif(output);
        }
        else
        {
            image.SaveAsJpeg(output);
        }
        return output.ToArray();
    }

    /// <summary>Builds red, green, blue, and white RGBA5551 pixels with the BMR format's required trailing padding.</summary>
    private static byte[] BuildBmr()
    {
        // Four little-endian RGBA5551 colors followed by BMR's eight padding bytes.
        return [0x1F, 0, 0xE0, 0x03, 0, 0x7C, 0xFF, 0x7F, 0, 0, 0, 0, 0, 0, 0, 0];
    }

    /// <summary>Builds a top-left-origin, uncompressed 32-bit TGA containing two distinct partially transparent pixels.</summary>
    private static byte[] BuildTga()
    {
        var data = new byte[26];
        data[2] = 2; // Uncompressed true-color image.
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 1);
        data[16] = 32;
        data[17] = 0x28; // Top-left origin and eight alpha bits.
        new byte[] { 51, 34, 17, 32, 102, 85, 68, 160 }.CopyTo(data, 18);
        return data;
    }

    /// <summary>Records cursor opening for synthetic archive-style inputs and rejects legacy byte or companion reads.</summary>
    private sealed class ObservedSource(string name, Func<Stream> open) : AssetSource
    {
        public int OpenCount { get; private set; }
        public CancellationToken OpenToken { get; private set; }
        public override string DisplayName => "synthetic.wad::" + name;
        public override string EntryName => name;

        /// <summary>Records the caller's token before invoking the fixture's cursor factory.</summary>
        public override Stream OpenRead(CancellationToken cancellationToken = default)
        {
            OpenCount++;
            OpenToken = cancellationToken;
            return open();
        }

        /// <summary>Rejects the legacy byte-array path so conversion must use the observable cursor.</summary>
        public override byte[] ReadBytes() =>
            throw new InvalidOperationException("Conversion must use the source cursor.");

        /// <summary>Rejects companion probes because every bitmap fixture is self-contained.</summary>
        public override bool CompanionExists(string nameWithExtension) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");

        /// <summary>Rejects exact-name companion reads that bitmap conversion must not request.</summary>
        public override byte[]? TryReadCompanion(string nameWithExtension) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");

        /// <summary>Rejects broader companion searches that bitmap conversion must not request.</summary>
        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null) =>
            throw new InvalidOperationException("Bitmap conversion must not read companions.");
    }

    /// <summary>Tracks cursor reads and disposal, optionally invoking a cancellation callback after a successful read.</summary>
    /// <param name="data">Original source bytes retained and optionally mutated only when the cursor closes.</param>
    /// <param name="afterRead">Optional deterministic callback after actual source reads.</param>
    /// <param name="afterClose">Optional deterministic callback at original source retirement.</param>
    private sealed class ObservedReadStream(byte[] data, Action? afterRead = null, Action? afterClose = null)
        : MemoryStream(data, writable: false)
    {
        public int ReadCount { get; private set; }
        public bool Disposed { get; private set; }

        /// <summary>Observes span-based reads and invokes the fixture callback before returning to the bounded reader.</summary>
        public override int Read(Span<byte> buffer)
        {
            var count = base.Read(buffer);
            ReadCount++;
            afterRead?.Invoke();
            return count;
        }

        /// <summary>Observes array-based reads so the fixture also detects callers using the older stream overload.</summary>
        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            ReadCount++;
            afterRead?.Invoke();
            return read;
        }

        /// <summary>Records disposal before delegating to the underlying memory stream.</summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing && !Disposed)
            {
                Disposed = true;
                afterClose?.Invoke();
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>Owns an isolated directory under the repository's TestOutput root with guarded recursive cleanup.</summary>
    private sealed class ScratchDirectory : IDisposable
    {
        private const string Prefix = "bitmap-conversion-tests-";
        private readonly string _outputRoot;

        /// <summary>Locates the repository from the test binary and creates a uniquely named output directory.</summary>
        public ScratchDirectory()
        {
            for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
                 directory != null;
                 directory = directory.Parent)
            {
                if (!Directory.Exists(System.IO.Path.Combine(directory.FullName, "src", "NeversoftMultitool"))
                    || !Directory.Exists(System.IO.Path.Combine(directory.FullName, "tests", "NeversoftMultitool.Tests")))
                {
                    continue;
                }

                _outputRoot = System.IO.Path.Combine(directory.FullName, "TestOutput");
                Path = System.IO.Path.Combine(_outputRoot, Prefix + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path);
                return;
            }

            throw new DirectoryNotFoundException("Could not locate repository TestOutput.");
        }

        public string Path { get; }

        /// <summary>Deletes this test's output only after the shared cleanup helper validates its parent and name.</summary>
        public void Dispose() => TestDirectoryCleanup.Delete(Path, _outputRoot, Prefix);
    }
}
