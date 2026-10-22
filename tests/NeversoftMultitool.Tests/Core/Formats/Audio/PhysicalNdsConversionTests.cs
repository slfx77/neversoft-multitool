// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.CLI;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks physical Nintendo DS wave conversion, complete decoder admission and bounded allocations.</summary>
public sealed class PhysicalNdsConversionTests
{
    /// <summary>Content dispatch preserves PCM8, PCM16, Nitro ADPCM and HWAS output independently of the filename extension.</summary>
    /// <param name="format">The independently authored content family and encoding.</param>
    [Theory]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    [InlineData("HWAS")]
    [InlineData("SWAV-ADPCM")]
    public async Task PhysicalConversionMatchesLegacyBytesAndDirectOverwrite(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = Source(format);
        var source = Path.Combine(directory.Path, "effect.unrelated");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var oracle = Path.Combine(directory.Path, "oracle");
        var expected = NdsAudioDecoder.ConvertToWav(data, "effect", oracle);
        Assert.True(expected.Success, expected.ErrorMessage);
        var expectedWave = await File.ReadAllBytesAsync(Path.Combine(oracle, "effect.wav"),
            TestContext.Current.CancellationToken);
        var output = Path.Combine(directory.Path, "nested", "output");
        var destination = Path.Combine(output, "effect.wav");

        var first = NdsAudioDecoder.ConvertToWav(source, output);

        AssertResult(expected, first);
        Assert.Equal(1, first.SamplesWritten);
        Assert.Equal(expectedWave, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        if (format == "SWAV-ADPCM")
        {
            short[] golden = [11, 13, 17, 16, 23, 4, 6, 8];
            using var wave = File.OpenRead(destination);
            Assert.Equal(60, wave.Length);
            for (var index = 0; index < golden.Length; index++)
            {
                Assert.Equal(golden[index], ReadSample(wave, index));
            }
        }
        AssertReleased(source);
        AssertReleased(destination);
        await File.WriteAllBytesAsync(destination, new byte[4096], TestContext.Current.CancellationToken);

        var second = NdsAudioDecoder.ConvertToWav(source, output);

        AssertResult(expected, second);
        Assert.Equal(expectedWave, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(data, await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(output)));
        AssertReleased(source);
        AssertReleased(destination);
    }

    /// <summary>A header-admitted STRM with a later invalid block start fails before any direct output is changed.</summary>
    /// <param name="priorDestination">Whether an independently authored sentinel already occupies the WAV destination.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LateStrmDecodeFailurePreservesPriorOutputAndMissingParents(bool priorDestination)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = Source("STRM")[..65];
        data[24] = 0;
        data[26] = 2;
        // The header admits needed=66 against actual=65+1. First starts64/65 are valid;
        // the second block starts66 and fails after the first two decoded samples.
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 64);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(44), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(48), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(52), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(60), 0);
        data[64] = 0x7F;
        var expected = NdsAudioDecoder.ConvertToWav(data, "late", Path.Combine(directory.Path, "oracle"));
        Assert.False(expected.Success);
        Assert.False(expected.Skipped);
        Assert.False(Directory.Exists(Path.Combine(directory.Path, "oracle")));
        var source = Path.Combine(directory.Path, "late.bin");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var output = Path.Combine(directory.Path, "output");
        var destination = Path.Combine(output, "late.wav");
        byte[] previous = [0xD4, 0x19, 0, 0xA7, 0x36];
        if (priorDestination)
        {
            Directory.CreateDirectory(output);
            await File.WriteAllBytesAsync(destination, previous, TestContext.Current.CancellationToken);
        }

        var actual = NdsAudioDecoder.ConvertToWav(source, output);

        AssertResult(expected, actual);
        if (priorDestination)
        {
            Assert.Equal(previous, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
            Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(output)));
            AssertReleased(destination);
        }
        else
        {
            Assert.False(Directory.Exists(output));
        }
        AssertReleased(source);
    }

    /// <summary>The original STRM interleaved-sample cap fails before either API can allocate a complete decoded array.</summary>
    [Fact]
    public async Task OversizedStrmSampleCountRetainsLegacyAdmissionError()
    {
        using var directory = new AudioConversionTestDirectory();
        var data = Source("STRM")[..64];
        // Two channels times 1073741824 frames exceed int.MaxValue. Zero encoded final bytes
        // keep the container small; the legacy decoder checks this cap before allocating samples.
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36), 1073741824);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 64);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(44), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(48), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(52), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56), 0);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(60), 1073741824);
        var expected = NdsAudioDecoder.ConvertToWav(data, "large", Path.Combine(directory.Path, "oracle"));
        Assert.False(expected.Success);
        Assert.Equal("STRM is too long to decode into a single buffer.", expected.ErrorMessage);
        var source = Path.Combine(directory.Path, "large.bin");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var output = Path.Combine(directory.Path, "absent");

        var actual = NdsAudioDecoder.ConvertToWav(source, output);

        AssertResult(expected, actual);
        Assert.False(Directory.Exists(output));
        Assert.False(Directory.Exists(Path.Combine(directory.Path, "oracle")));
        AssertReleased(source);
    }

    /// <summary>Foreign and valid zero-sample waves retain their skip classification before output creation.</summary>
    /// <param name="format">Foreign content or one of the three empty wave families.</param>
    [Theory]
    [InlineData("foreign")]
    [InlineData("SWAV")]
    [InlineData("STRM")]
    [InlineData("HWAS")]
    public async Task ForeignAndEmptyPhysicalWavesRemainSkipped(string format)
    {
        using var directory = new AudioConversionTestDirectory();
        var data = EmptySource(format);
        var source = Path.Combine(directory.Path, "skipped.bin");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var expected = NdsAudioDecoder.ConvertToWav(data, "skipped", Path.Combine(directory.Path, "oracle"));
        var output = Path.Combine(directory.Path, "absent");

        var actual = NdsAudioDecoder.ConvertToWav(source, output);

        AssertResult(expected, actual);
        Assert.True(actual.Skipped);
        Assert.False(actual.Success);
        Assert.Equal(0, actual.SamplesWritten);
        Assert.Equal(format == "foreign" ? "Not a Nitro SWAV or STRM wave, or a .hwas stream"
            : "Wave carries no samples", actual.ErrorMessage);
        Assert.False(Directory.Exists(output));
        Assert.False(Directory.Exists(Path.Combine(directory.Path, "oracle")));
        AssertReleased(source);
    }

    /// <summary>A stereo STRM packed into an input named .wav may be overwritten after complete original input admission.</summary>
    [Fact]
    public async Task PhysicalConversionAllowsIdenticalInputAndOutputPath()
    {
        using var directory = new AudioConversionTestDirectory();
        var data = Source("STRM");
        var source = Path.Combine(directory.Path, "same.wav");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var oracle = Path.Combine(directory.Path, "oracle");
        var expected = NdsAudioDecoder.ConvertToWav(data, "same", oracle);
        Assert.True(expected.Success, expected.ErrorMessage);

        var actual = NdsAudioDecoder.ConvertToWav(source, directory.Path);

        AssertResult(expected, actual);
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(oracle, "same.wav"), TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(source, Assert.Single(Directory.EnumerateFiles(directory.Path)));
        AssertReleased(source);
    }

    /// <summary>Missing physical inputs retain the existing ordinary I/O error result and create no output.</summary>
    [Fact]
    public void MissingInputReturnsErrorWithoutCreatingOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, "missing.bin");
        var output = Path.Combine(directory.Path, "absent");
        var expected = Assert.Throws<FileNotFoundException>(() => File.ReadAllBytes(source));

        var actual = NdsAudioDecoder.ConvertToWav(source, output);

        Assert.False(actual.Success);
        Assert.False(actual.Skipped);
        Assert.Equal(0, actual.SamplesWritten);
        Assert.Equal(expected.Message, actual.ErrorMessage);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>Null and empty physical source arguments retain their original throwing boundary.</summary>
    /// <param name="source">The invalid original physical path argument.</param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void InvalidPhysicalPathArgumentsStillThrow(string? source)
    {
        using var directory = new AudioConversionTestDirectory();
        var output = Path.Combine(directory.Path, "absent");
        var expected = Assert.ThrowsAny<ArgumentException>(() => File.ReadAllBytes(source!));

        var actual = Assert.ThrowsAny<ArgumentException>(() => NdsAudioDecoder.ConvertToWav(source!, output));

        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>A physical filename whose stem is whitespace retains the plain-stem gate before output creation.</summary>
    [Fact]
    public async Task WhitespacePhysicalStemRetainsPlainNameError()
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, "   .bin");
        await File.WriteAllBytesAsync(source, Source("SWAV"), TestContext.Current.CancellationToken);
        var output = Path.Combine(directory.Path, "absent");

        var actual = NdsAudioDecoder.ConvertToWav(source, output);

        Assert.False(actual.Success);
        Assert.False(actual.Skipped);
        Assert.Equal(0, actual.SamplesWritten);
        Assert.Equal("Output stem must be a plain file-name stem.", actual.ErrorMessage);
        Assert.False(Directory.Exists(output));
        AssertReleased(source);
    }

    /// <summary>A sparse physical PCM8 SWAV converts without complete two-MiB encoded or four-MiB PCM arrays.</summary>
    /// <remarks>Only a 44-byte prefix and final sample byte are written after SetLength. Setup, tiny warmup and
    /// bounded output-coordinate checks are outside the synchronous allocation interval; no forced collection occurs.</remarks>
    [Fact]
    public async Task WarmedPcm8SwavConversionUsesBoundedAllocations()
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, "large.bin");
        var prefix = Source("SWAV")[..44];
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(20), 20 + 2 * 1024 * 1024);
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(32), 524288);
        await using (var input = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                         4096, FileOptions.Asynchronous))
        {
            input.SetLength(36 + 2 * 1024 * 1024);
            await input.WriteAsync(prefix, TestContext.Current.CancellationToken);
            input.Position = input.Length - 1;
            await input.WriteAsync(new byte[] { 0xFF }, TestContext.Current.CancellationToken);
        }
        var warmSource = Path.Combine(directory.Path, "warm.bin");
        await File.WriteAllBytesAsync(warmSource, Source("SWAV"), TestContext.Current.CancellationToken);
        var warm = NdsAudioDecoder.ConvertToWav(warmSource, Path.Combine(directory.Path, "warm"));
        Assert.True(warm.Success, warm.ErrorMessage);
        var output = Path.Combine(directory.Path, "measured");
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        var actual = NdsAudioDecoder.ConvertToWav(source, output);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(1, actual.SamplesWritten);
        Assert.True(allocated < 1024 * 1024,
            $"Physical PCM8 SWAV conversion allocated {allocated:N0} managed bytes.");
        var destination = Path.Combine(output, "large.wav");
        using (var wave = File.OpenRead(destination))
        {
            Assert.Equal(4194348, wave.Length);
            Span<byte> header = stackalloc byte[44];
            wave.ReadExactly(header);
            Assert.True(header[..4].SequenceEqual("RIFF"u8));
            Assert.True(header.Slice(36, 4).SequenceEqual("data"u8));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(header[20..]));
            Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(header[22..]));
            Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(header[24..]));
            Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(header[34..]));
            Assert.Equal(4194304, BinaryPrimitives.ReadInt32LittleEndian(header[40..]));
            short[] first = [0, 256, 32512, -32768, -256, -32512, 16384, -16384];
            for (var index = 0; index < first.Length; index++)
            {
                Assert.Equal(first[index], ReadSample(wave, index));
            }
            Assert.Equal((short)0, ReadSample(wave, 8));
            Assert.Equal((short)-256, ReadSample(wave, 2097151));
        }
        AssertReleased(source);
        AssertReleased(destination);
        AssertReleased(warmSource);
        AssertReleased(Path.Combine(directory.Path, "warm", "warm.wav"));
    }

    /// <summary>Reuses independent tiny file layouts and adds the existing hand-calculated Nitro ADPCM golden block.</summary>
    /// <param name="format">SWAV PCM8, STRM PCM16, HWAS or SWAV ADPCM.</param>
    /// <returns>Only the small encoded input, including its authored ignored padding.</returns>
    private static byte[] Source(string format)
    {
        if (format != "SWAV-ADPCM")
        {
            return NdsAudioCommandStreamingFixtures.Create(format).Input;
        }
        var input = NdsAudioCommandStreamingFixtures.Create("SWAV").Input;
        input[24] = 2;
        new byte[] { 0, 0, 0, 0, 0x07, 0x81, 0xF2, 0 }.CopyTo(input, 36);
        return input;
    }

    /// <summary>Authors foreign content or valid zero-sample variants of the existing independent tiny layouts.</summary>
    /// <param name="format">The foreign or zero-sample family.</param>
    /// <returns>A bounded source accepted as foreign or empty without contradictory size fields.</returns>
    private static byte[] EmptySource(string format)
    {
        if (format == "foreign")
        {
            return [0x7F, 0x80];
        }
        var data = Source(format);
        switch (format)
        {
            case "SWAV":
                Array.Resize(ref data, 36);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 20);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(32), 0);
                break;
            case "STRM":
                Array.Resize(ref data, 64);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(36), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(40), 64);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(44), 1);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(48), 1);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(52), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(56), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(60), 0);
                break;
            case "HWAS":
                Array.Resize(ref data, 512);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), 0);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24), 0);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(format));
        }
        return data;
    }

    /// <summary>Compares the complete public conversion result against the unchanged byte compatibility oracle.</summary>
    /// <param name="expected">The unchanged byte overload result.</param>
    /// <param name="actual">The public physical overload result.</param>
    private static void AssertResult(AudioConvertResult expected, AudioConvertResult actual)
    {
        Assert.Equal(expected.Success, actual.Success);
        Assert.Equal(expected.Skipped, actual.Skipped);
        Assert.Equal(expected.SamplesWritten, actual.SamplesWritten);
        Assert.Equal(expected.ErrorMessage, actual.ErrorMessage);
        Assert.Equal(expected.Notice, actual.Notice);
    }

    /// <summary>Reads one independently selected PCM coordinate without loading a complete output.</summary>
    /// <param name="wave">The test-owned standard WAV cursor.</param>
    /// <param name="index">The zero-based interleaved signed sample coordinate.</param>
    /// <returns>The exact little-endian PCM16 sample.</returns>
    private static short ReadSample(FileStream wave, long index)
    {
        wave.Position = 44 + index * sizeof(short);
        Span<byte> value = stackalloc byte[sizeof(short)];
        wave.ReadExactly(value);
        return BinaryPrimitives.ReadInt16LittleEndian(value);
    }

    /// <summary>Proves each completed call released its physical input or direct WAV output handle.</summary>
    /// <param name="path">The existing test-owned source or destination.</param>
    private static void AssertReleased(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(input.CanRead);
    }
}
