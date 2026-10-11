using System.Buffers.Binary;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks actual disambiguated audio callers with managed fixtures and no external decoding process.</summary>
/// <param name="output">Records the measured allocation bound for the warmed synchronous CLI route.</param>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class AudioStreamingCommandTests(ITestOutputHelper output)
{
    /// <summary>The PCM values authored by the existing KAT fixture builder.</summary>
    private static readonly int[] _katSamples = [0x1234];

    /// <summary>One complete KAT sample containing two signed PCM16 values.</summary>
    private static readonly int[] _katSizes = [4];

    /// <summary>Independent SHA-256 suffix expectations for the two original same-stem filenames.</summary>
    private static readonly string[] _managedOutputs = ["same_4ad0a68d/000.wav", "same_5f349a7a.wav"];

    /// <summary>Known managed codecs retain exact samples, independently calculated output names and original inputs.</summary>
    /// <param name="verbose">Whether the existing command reports each completed source.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DuplicateStemsPreserveManagedSamplesAndOutputNames(bool verbose)
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        var adx = CreateAdx();
        var kat = SfxTestBuilder.CreateKat(_katSamples, _katSizes, 22050);
        await WriteManagedPairAsync(input, adx, kat);

        var (result, text) = Execute(input, destination, verbose, TestContext.Current.CancellationToken);

        Assert.Equal(0, result);
        Assert.Contains("Found 2 audio file(s)", text, StringComparison.Ordinal);
        Assert.Contains("Converted 2/2 files (2 WAV files, 0 failed) in ", text, StringComparison.Ordinal);
        if (verbose)
        {
            Assert.Contains("same.adx: OK", text, StringComparison.Ordinal);
            Assert.Contains("same.kat: OK", text, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("same.adx:", text, StringComparison.Ordinal);
            Assert.DoesNotContain("same.kat:", text, StringComparison.Ordinal);
        }

        await AssertManagedOutputsAsync(destination);
        await AssertOriginalInputAsync(Path.Combine(input, "same.adx"), adx);
        await AssertOriginalInputAsync(Path.Combine(input, "same.kat"), kat);
    }

    /// <summary>A malformed disambiguated source retains its original codec error beside a successful companion input.</summary>
    /// <param name="badAdx">Whether the ADX frame rather than the KAT sample is truncated.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MalformedDuplicatePreservesCodecErrorAndSuccessfulOutput(bool badAdx)
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        var adx = CreateAdx(complete: !badAdx);
        var kat = SfxTestBuilder.CreateKat(_katSamples, _katSizes, 22050);
        if (!badAdx)
        {
            kat = kat[..^1];
        }
        await WriteManagedPairAsync(input, adx, kat);

        var (result, text) = Execute(input, destination, true, TestContext.Current.CancellationToken);

        Assert.Equal(1, result);
        var expectedError = badAdx
            ? "same.adx: ADX payload is truncated: header declares 32 samples per channel " +
                "requiring 18 bytes, but only 0 bytes are available."
            : "same.kat: KAT entry 0 data range (48, 4) extends past end of file (51 bytes)";
        Assert.Contains(expectedError, text, StringComparison.Ordinal);
        Assert.Contains("Converted 1/2 files (1 WAV files, 1 failed) in ", text, StringComparison.Ordinal);
        var written = Assert.Single(Directory.GetFiles(destination, "*.wav", SearchOption.AllDirectories));
        Assert.Equal(badAdx ? _managedOutputs[0] : _managedOutputs[1],
            Path.GetRelativePath(destination, written).Replace('\\', '/'));
        await AssertWaveAsync(written, badAdx ? 22050 : 44100, badAdx ? 2 : 32, !badAdx);
        await AssertOriginalInputAsync(Path.Combine(input, "same.adx"), adx);
        await AssertOriginalInputAsync(Path.Combine(input, "same.kat"), kat);
    }

    /// <summary>Rejected ATRAC and VID1 names keep the CLI's nonfailure skip policy without starting a decoder.</summary>
    /// <param name="extension">The original extension whose duplicate stem exercises the renamed-output route.</param>
    /// <param name="expectedSkip">The unchanged format gate diagnostic.</param>
    [Theory]
    [InlineData(".at3", "Not a RIFF/WAVE ATRAC3 container")]
    [InlineData(".vid", "Not a VID1 movie")]
    [InlineData(".ogg", "Not a VID1 movie")]
    public async Task DisambiguatedFormatGatePreservesSkippedResult(string extension, string expectedSkip)
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        var adx = CreateAdx();
        byte[] rejected = "NOPE"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(input, "same.adx"), adx, TestContext.Current.CancellationToken);
        var rejectedPath = Path.Combine(input, "same" + extension);
        await File.WriteAllBytesAsync(rejectedPath, rejected, TestContext.Current.CancellationToken);

        var (result, text) = Execute(input, destination, true, TestContext.Current.CancellationToken);

        Assert.Equal(0, result);
        Assert.Contains($"same{extension}: {expectedSkip}", text, StringComparison.Ordinal);
        Assert.Contains("same.adx: OK", text, StringComparison.Ordinal);
        Assert.Contains("Converted 1/2 files (1 WAV files, 0 failed) in ", text, StringComparison.Ordinal);
        Assert.Contains("(1 not this format)", text, StringComparison.Ordinal);
        var written = Assert.Single(Directory.GetFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Equal("same_5f349a7a.wav", Path.GetFileName(written));
        await AssertWaveAsync(written, 44100, 32, true);
        await AssertOriginalInputAsync(Path.Combine(input, "same.adx"), adx);
        await AssertOriginalInputAsync(rejectedPath, rejected);
    }

    /// <summary>Already canceled CLI execution admits none of the changed codec callers or their destinations.</summary>
    /// <param name="extension">The original codec filename selected before cancellation is checked.</param>
    [Theory]
    [InlineData(".adx")]
    [InlineData(".at3")]
    [InlineData(".vid")]
    [InlineData(".kat")]
    public async Task PreCanceledExecutionPreservesOriginalTokenAndInput(string extension)
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "not-created");
        Directory.CreateDirectory(input);
        var path = Path.Combine(input, "same" + extension);
        var original = CreateAdx();
        await File.WriteAllBytesAsync(path, original, TestContext.Current.CancellationToken);
        var token = new CancellationToken(true);

        var error = Assert.ThrowsAny<OperationCanceledException>(() => Execute(input, destination, true, token));

        Assert.Equal(token, error.CancellationToken);
        Assert.False(Directory.Exists(destination));
        await AssertOriginalInputAsync(path, original);
    }

    /// <summary>Unused encoded tail bytes do not become a whole-payload array in the warmed actual renamed ADX caller.</summary>
    /// <remarks>The generous managed allocation bound detects an 8 MiB transport array, not elapsed-time performance.
    /// Fixture creation, warmup and output/source verification occur outside the measured synchronous command.</remarks>
    [Fact]
    public async Task DisambiguatedAdxDoesNotAllocateAnEncodedTailBuffer()
    {
        const int tailBytes = 8 * 1024 * 1024;
        const long maximumCallerAllocations = 4 * 1024 * 1024;
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        var adx = CreateAdx(tail: tailBytes);
        var kat = SfxTestBuilder.CreateKat(_katSamples, _katSizes, 22050);
        await WriteManagedPairAsync(input, adx, kat);
        Assert.Equal(0, Execute(input, destination, false, TestContext.Current.CancellationToken).Result);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var (result, text) = Execute(input, destination, false, TestContext.Current.CancellationToken);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        output.WriteLine($"Warmed disambiguated ADX caller allocated {allocated:N0} managed bytes " +
            $"with an independently prepared {tailBytes:N0}-byte encoded tail.");
        Assert.Equal(0, result);
        Assert.Contains("Converted 2/2 files (2 WAV files, 0 failed) in ", text, StringComparison.Ordinal);
        Assert.InRange(allocated, 0, maximumCallerAllocations);
        await AssertManagedOutputsAsync(destination);
        await AssertOriginalInputAsync(Path.Combine(input, "same.adx"), adx);
        await AssertOriginalInputAsync(Path.Combine(input, "same.kat"), kat);
    }

    /// <summary>Runs one actual command through the existing nonparallel console capture without changing its options.</summary>
    /// <param name="input">The directory containing only this test's original files.</param>
    /// <param name="destination">The existing command's output destination.</param>
    /// <param name="verbose">Whether individual legacy status messages are emitted.</param>
    /// <param name="token">The exact caller cancellation token.</param>
    /// <returns>The original exit result and captured plain console text.</returns>
    private static (int Result, string Text) Execute(string input, string destination, bool verbose,
        CancellationToken token)
    {
        var result = -1;
        var text = CliConsoleCapture.Run(() => result = AudioCommand.Execute(input, destination, verbose, 0,
            cancellationToken: token));
        return (result, text);
    }

    /// <summary>Writes the two original same-stem sources before execution or allocation measurement begins.</summary>
    /// <param name="input">The isolated source directory.</param>
    /// <param name="adx">The authored ADX bytes, including any opaque trailing bytes.</param>
    /// <param name="kat">The original independently authored KAT bank.</param>
    private static async Task WriteManagedPairAsync(string input, byte[] adx, byte[] kat)
    {
        Directory.CreateDirectory(input);
        await File.WriteAllBytesAsync(Path.Combine(input, "same.adx"), adx, TestContext.Current.CancellationToken);
        await File.WriteAllBytesAsync(Path.Combine(input, "same.kat"), kat, TestContext.Current.CancellationToken);
    }

    /// <summary>Checks independently calculated disambiguated filenames and the exact emitted managed PCM samples.</summary>
    /// <param name="destination">The actual command's complete output tree.</param>
    private static async Task AssertManagedOutputsAsync(string destination)
    {
        var written = Directory.GetFiles(destination, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(destination, path).Replace('\\', '/'))
            .Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(_managedOutputs, written);
        await AssertWaveAsync(Path.Combine(destination, "same_5f349a7a.wav"), 44100, 32, true);
        await AssertWaveAsync(Path.Combine(destination, "same_4ad0a68d", "000.wav"), 22050, 2, false);
    }

    /// <summary>Validates the actual WAV header, exact frame count and independently known PCM16 values.</summary>
    /// <param name="path">The emitted WAV path.</param>
    /// <param name="rate">The source's authored sample rate.</param>
    /// <param name="frames">The source's declared decoded mono frames.</param>
    /// <param name="silent">Whether a zero ADX frame produces silence instead of the KAT fixture's two signed values.</param>
    private static async Task AssertWaveAsync(string path, int rate, int frames, bool silent)
    {
        var data = await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken);
        Assert.Equal(44 + frames * 2, data.Length);
        Assert.True(data.AsSpan(0, 4).SequenceEqual("RIFF"u8));
        Assert.True(data.AsSpan(8, 4).SequenceEqual("WAVE"u8));
        Assert.Equal(data.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(20, 2)));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(22, 2)));
        Assert.Equal(rate, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(24, 4)));
        Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(34, 2)));
        Assert.True(data.AsSpan(36, 4).SequenceEqual("data"u8));
        Assert.Equal(frames * 2, BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(40, 4)));
        for (var frame = 0; frame < frames; frame++)
        {
            var katSample = frame == 0 ? 0x1234 : -0x1234;
            var expected = silent ? 0 : katSample;
            Assert.Equal(expected, BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(44 + frame * 2, 2)));
        }
    }

    /// <summary>Proves each original file remains unchanged and exclusively reopenable with a bounded verification buffer.</summary>
    /// <param name="path">The original input which must no longer have a conversion-owned open cursor.</param>
    /// <param name="original">The independently retained authored input bytes.</param>
    private static async Task AssertOriginalInputAsync(string path, byte[] original)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None,
            64 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        Assert.Equal(original.Length, stream.Length);
        var buffer = new byte[64 * 1024];
        var position = 0;
        while (position < original.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, original.Length - position)),
                TestContext.Current.CancellationToken);
            Assert.True(count > 0);
            Assert.True(original.AsSpan(position, count).SequenceEqual(buffer.AsSpan(0, count)));
            position += count;
        }
        Assert.Equal(0, await stream.ReadAsync(buffer.AsMemory(0, 1), TestContext.Current.CancellationToken));
    }

    /// <summary>Authors one mono ADX frame with 32 exact silent samples and optional unused encoded tail bytes.</summary>
    /// <param name="complete">Whether the declared frame bytes are present.</param>
    /// <param name="tail">The number of opaque bytes after the complete frame.</param>
    /// <returns>A small independent header and frame, followed by any requested zero-filled tail.</returns>
    private static byte[] CreateAdx(bool complete = true, int tail = 0)
    {
        var bytes = new byte[18 + (complete ? 18 : 0) + tail];
        BinaryPrimitives.WriteUInt16BigEndian(bytes, 0x8000);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(2), 14);
        bytes[4] = 3;
        bytes[5] = 18;
        bytes[6] = 4;
        bytes[7] = 1;
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 44100);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), 32);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(16), 500);
        return bytes;
    }
}
