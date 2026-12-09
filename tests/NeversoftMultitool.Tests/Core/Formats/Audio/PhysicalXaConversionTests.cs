// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks physical XA compatibility, independent format choices and bounded conversion allocations.</summary>
public sealed class PhysicalXaConversionTests
{
    /// <summary>The independent fixed filename expected for each single-file output.</summary>
    private static readonly string[] ExpectedSingleOutputNames = ["audio.wav"];

    /// <summary>Physical raw, mono, stereo and interleaved XA retain exact legacy bytes and direct overwrite behavior.</summary>
    /// <param name="kind">The independently authored raw or normalized-sector layout.</param>
    [Theory]
    [InlineData("raw")]
    [InlineData("mono")]
    [InlineData("stereo")]
    [InlineData("multichannel")]
    public async Task PhysicalConversionMatchesLegacyBytesAndChannelFormats(string kind)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create(kind);
        var source = Path.Combine(fixture.Root, "audio.xa");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var expected = XaDecoder.ConvertToWav(data, "audio", fixture.Expected);
        Assert.True(expected.Success, expected.ErrorMessage);

        var first = XaDecoder.ConvertToWav(source, fixture.Actual);

        Assert.True(first.Success, first.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, first.SamplesWritten);
        Assert.Equal(kind == "multichannel" ? 3 : 1, first.SamplesWritten);
        AssertEquivalentOutputs(fixture.Expected, fixture.Actual);
        AssertExpectedFormats(fixture.Actual, kind);
        AssertReleased(source);
        var previous = new byte[64 * 1024];
        foreach (var relative in Files(fixture.Actual))
        {
            var destination = Path.Combine(fixture.Actual, relative);
            AssertReleased(destination);
            await File.WriteAllBytesAsync(destination, previous, TestContext.Current.CancellationToken);
        }

        var second = XaDecoder.ConvertToWav(source, fixture.Actual);

        Assert.True(second.Success, second.ErrorMessage);
        Assert.Equal(expected.SamplesWritten, second.SamplesWritten);
        AssertEquivalentOutputs(fixture.Expected, fixture.Actual);
        Assert.Equal(data, await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        AssertReleased(source);
        foreach (var relative in Files(fixture.Actual))
        {
            AssertReleased(Path.Combine(fixture.Actual, relative));
        }
    }

    /// <summary>A later mismatched subheader retains the whole-input raw or unrecognized fallback before sectored output.</summary>
    /// <param name="sectors">The independent number of complete 2336-byte sectors.</param>
    /// <param name="success">Whether the malformed stream is also an integral number of 128-byte raw groups.</param>
    [Theory]
    [InlineData(2, false)]
    [InlineData(4, true)]
    public async Task RepeatedSubheaderMismatchPreservesLegacyFallback(int sectors, bool success)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Join(Enumerable.Range(0, sectors)
            .Select(index => XaStreamConversionFixture.Audio((byte)(index + 1), 0, 0x21)).ToArray());
        data[(sectors - 1) * 2336 + 4] ^= 1;
        var source = Path.Combine(fixture.Root, "audio.xa");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var expected = XaDecoder.ConvertToWav(data, "audio", fixture.Expected);
        var output = Path.Combine(fixture.Actual, "absent");

        var actual = XaDecoder.ConvertToWav(source, output);

        Assert.Equal(success, actual.Success);
        Assert.Equal(expected.Success, actual.Success);
        Assert.Equal(expected.SamplesWritten, actual.SamplesWritten);
        Assert.Equal(expected.ErrorMessage, actual.ErrorMessage);
        AssertEquivalentOutputs(fixture.Expected, output);
        Assert.False(Directory.Exists(Path.Combine(output, "audio")));
        if (success)
        {
            // Four sectors form 73 raw groups: 73 * 224 interleaved samples.
            AssertWaveFormat(Path.Combine(output, "audio.wav"), 37800, 2, 16352);
            AssertReleased(Path.Combine(output, "audio.wav"));
        }
        else
        {
            Assert.Equal("Unrecognized XA format", actual.ErrorMessage);
            Assert.False(Directory.Exists(output));
        }
        AssertReleased(source);
    }

    /// <summary>A flat raw or single-channel packed input named .wav may be replaced by its decoded output.</summary>
    /// <param name="kind">The raw or single-channel normalized input, both producing one flat WAV.</param>
    [Theory]
    [InlineData("raw")]
    [InlineData("mono")]
    public async Task PhysicalConversionAllowsIdenticalInputAndOutputPath(string kind)
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create(kind);
        var source = Path.Combine(fixture.Actual, "same.wav");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var expected = XaDecoder.ConvertToWav(data, "same", fixture.Expected);
        Assert.True(expected.Success, expected.ErrorMessage);

        var actual = XaDecoder.ConvertToWav(source, fixture.Actual);

        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(1, actual.SamplesWritten);
        AssertEquivalentOutputs(fixture.Expected, fixture.Actual);
        Assert.Equal(source, Assert.Single(Directory.EnumerateFileSystemEntries(fixture.Actual)));
        AssertReleased(source);
    }

    /// <summary>Ascending channel output preserves the first completed WAV when a later direct destination is blocked.</summary>
    [Fact]
    public async Task BlockedLaterChannelRetainsEarlierDirectOutputAndLegacyZeroCount()
    {
        using var fixture = new XaStreamConversionFixture();
        var data = XaStreamConversionFixture.Create("multichannel");
        var source = Path.Combine(fixture.Root, "audio.xa");
        await File.WriteAllBytesAsync(source, data, TestContext.Current.CancellationToken);
        var expected = XaDecoder.ConvertToWav(data, "audio", fixture.Expected);
        Assert.True(expected.Success, expected.ErrorMessage);
        var channelDirectory = Path.Combine(fixture.Actual, "audio");
        Directory.CreateDirectory(channelDirectory);
        var first = Path.Combine(channelDirectory, "ch02.wav");
        await File.WriteAllBytesAsync(first, new byte[64 * 1024], TestContext.Current.CancellationToken);
        var blocked = Path.Combine(channelDirectory, "ch05.wav");
        Directory.CreateDirectory(blocked);
        var outputFailure = Assert.ThrowsAny<Exception>(() =>
        {
            using var ignored = File.Create(blocked);
        });

        var actual = XaDecoder.ConvertToWav(source, fixture.Actual);

        Assert.False(actual.Success);
        Assert.Equal(0, actual.SamplesWritten);
        Assert.Equal(outputFailure.Message, actual.ErrorMessage);
        Assert.Equal(new[] { Path.Combine("audio", "ch02.wav") }, Files(fixture.Actual));
        Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(fixture.Expected, "audio", "ch02.wav"),
                TestContext.Current.CancellationToken),
            await File.ReadAllBytesAsync(first, TestContext.Current.CancellationToken));
        Assert.True(Directory.Exists(blocked));
        Assert.Empty(Directory.EnumerateFileSystemEntries(blocked));
        Assert.False(File.Exists(Path.Combine(channelDirectory, "ch07.wav")));
        AssertReleased(first);
        AssertReleased(source);
    }

    /// <summary>Missing original input retains the physical file-not-found result without creating destination parents.</summary>
    [Fact]
    public void MissingInputDoesNotCreateOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, "missing.xa");
        var output = Path.Combine(directory.Path, "absent", "output");
        var expected = Assert.Throws<FileNotFoundException>(() => File.ReadAllBytes(source));

        var actual = XaDecoder.ConvertToWav(source, output);

        Assert.False(actual.Success);
        Assert.Equal(0, actual.SamplesWritten);
        Assert.Equal(expected.Message, actual.ErrorMessage);
        Assert.False(Directory.Exists(Path.Combine(directory.Path, "absent")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>A physical 2 MiB raw input converts with bounded allocations and independently checked PCM coordinates.</summary>
    /// <remarks>Only one 128-byte group is written after SetLength; remaining groups are zero. A separate tiny
    /// warmup, setup and output checks are outside measurement. The one-MiB ceiling rejects a full encoded array
    /// as well as the 7,340,032-byte PCM payload; no complete output is loaded or forced collection performed.</remarks>
    [Fact]
    public async Task WarmedRawConversionDoesNotAllocateCompleteInputOrPcm()
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, "large.xa");
        var group = new byte[128];
        group.AsSpan(0, 16).Fill(0x0C);
        group.AsSpan(16).Fill(0x21);
        await using (var input = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                         4096, FileOptions.Asynchronous))
        {
            input.SetLength(2 * 1024 * 1024);
            await input.WriteAsync(group, TestContext.Current.CancellationToken);
        }
        var warmSource = Path.Combine(directory.Path, "warm.xa");
        await File.WriteAllBytesAsync(warmSource, XaStreamConversionFixture.Create("raw"),
            TestContext.Current.CancellationToken);
        var warm = XaDecoder.ConvertToWav(warmSource, Path.Combine(directory.Path, "warm"));
        Assert.True(warm.Success, warm.ErrorMessage);
        Assert.Equal(1, warm.SamplesWritten);
        var output = Path.Combine(directory.Path, "measured");
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        var actual = XaDecoder.ConvertToWav(source, output);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.True(actual.Success, actual.ErrorMessage);
        Assert.Equal(1, actual.SamplesWritten);
        Assert.True(allocated < 1024 * 1024,
            $"Physical raw XA conversion allocated {allocated:N0} managed bytes.");
        var destination = Path.Combine(output, "large.wav");
        AssertWaveFormat(destination, 37800, 2, 3670016);
        using (var wave = File.OpenRead(destination))
        {
            Assert.Equal(7340076, wave.Length);
            Assert.Equal((short)1, ReadSample(wave, 0));
            Assert.Equal((short)2, ReadSample(wave, 1));
            Assert.Equal((short)1, ReadSample(wave, 222));
            Assert.Equal((short)2, ReadSample(wave, 223));
            Assert.Equal((short)0, ReadSample(wave, 224));
            Assert.Equal((short)0, ReadSample(wave, 225));
            Assert.Equal((short)0, ReadSample(wave, 3670015));
        }
        AssertReleased(source);
        AssertReleased(destination);
        AssertReleased(warmSource);
        AssertReleased(Path.Combine(directory.Path, "warm", "warm.wav"));
    }

    /// <summary>Compares every small reference WAV with the complete physical output, including unexpected stage files.</summary>
    /// <param name="expected">The unchanged byte overload's isolated output directory.</param>
    /// <param name="actual">The public physical overload's isolated output directory.</param>
    private static void AssertEquivalentOutputs(string expected, string actual)
    {
        var paths = Files(expected);
        Assert.Equal(paths, Files(actual));
        foreach (var relative in paths)
        {
            Assert.Equal(File.ReadAllBytes(Path.Combine(expected, relative)), File.ReadAllBytes(Path.Combine(actual, relative)));
        }
    }

    /// <summary>States each channel's format and ascending channel names independently of either converter: a channel
    /// with any stereo sector is stereo, and its mono sectors count twice.</summary>
    /// <param name="directory">The physical conversion output root.</param>
    /// <param name="kind">The independently authored compatibility layout.</param>
    private static void AssertExpectedFormats(string directory, string kind)
    {
        if (kind == "multichannel")
        {
            Assert.Equal(new[] { Path.Combine("audio", "ch02.wav"), Path.Combine("audio", "ch05.wav"),
                Path.Combine("audio", "ch07.wav") }, Files(directory));
            AssertWaveFormat(Path.Combine(directory, "audio", "ch02.wav"), 37800, 1, 8064);
            AssertWaveFormat(Path.Combine(directory, "audio", "ch05.wav"), 18900, 2, 12096);
            AssertWaveFormat(Path.Combine(directory, "audio", "ch07.wav"), 37800, 2, 12096);
            return;
        }
        var format = kind switch
        {
            "raw" => (Rate: 37800, Channels: 2, Samples: 672),
            "mono" => (Rate: 37800, Channels: 1, Samples: 8064),
            "stereo" => (Rate: 18900, Channels: 2, Samples: 12096),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        Assert.Equal(ExpectedSingleOutputNames, Files(directory));
        AssertWaveFormat(Path.Combine(directory, "audio.wav"), format.Rate, format.Channels, format.Samples);
    }

    /// <summary>Reads only a standard PCM header and actual extent, including for the large allocation regression.</summary>
    /// <param name="path">The completed expected-path WAV.</param>
    /// <param name="rate">The independently expected first-sector or raw sample rate.</param>
    /// <param name="channels">The independently expected interleaved channel count.</param>
    /// <param name="samples">The independently expected total interleaved sample count.</param>
    private static void AssertWaveFormat(string path, int rate, int channels, int samples)
    {
        using var wave = File.OpenRead(path);
        Span<byte> header = stackalloc byte[44];
        wave.ReadExactly(header);
        Assert.True(header[..4].SequenceEqual("RIFF"u8));
        Assert.True(header.Slice(8, 8).SequenceEqual("WAVEfmt "u8));
        Assert.True(header.Slice(36, 4).SequenceEqual("data"u8));
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(header[20..]));
        Assert.Equal(channels, BinaryPrimitives.ReadUInt16LittleEndian(header[22..]));
        Assert.Equal(rate, BinaryPrimitives.ReadInt32LittleEndian(header[24..]));
        Assert.Equal(16, BinaryPrimitives.ReadUInt16LittleEndian(header[34..]));
        Assert.Equal(samples * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(header[40..]));
        Assert.Equal(44L + samples * sizeof(short), wave.Length);
    }

    /// <summary>Lists only a bounded fixture's installed or unexpectedly staged files in stable relative-path order.</summary>
    /// <param name="directory">An isolated output directory that may not yet exist.</param>
    /// <returns>The complete bounded relative file list, or an empty list for an absent output directory.</returns>
    private static string[] Files(string directory) => Directory.Exists(directory)
        ? Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(directory, path)).Order(StringComparer.Ordinal).ToArray()
        : [];

    /// <summary>Reads one independently selected PCM sample without loading the complete output.</summary>
    /// <param name="wave">The retained test-owned standard WAV cursor.</param>
    /// <param name="index">The zero-based interleaved PCM sample coordinate.</param>
    /// <returns>The exact little-endian signed sample.</returns>
    private static short ReadSample(FileStream wave, long index)
    {
        wave.Position = 44 + index * sizeof(short);
        Span<byte> sample = stackalloc byte[sizeof(short)];
        wave.ReadExactly(sample);
        return BinaryPrimitives.ReadInt16LittleEndian(sample);
    }

    /// <summary>Proves completed physical calls released their original input and direct output handles.</summary>
    /// <param name="path">An existing test-owned source or output file.</param>
    private static void AssertReleased(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(input.CanRead);
    }
}
