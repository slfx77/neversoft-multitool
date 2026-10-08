using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Rle;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Rle;

/// <summary>Verifies portable bitmap conversion pixels, source preservation, cursor ownership, and cancellation.</summary>
public sealed class BitmapConversionTests
{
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
    private sealed class ObservedReadStream(byte[] data, Action? afterRead = null) : MemoryStream(data, writable: false)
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
            Disposed = true;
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
