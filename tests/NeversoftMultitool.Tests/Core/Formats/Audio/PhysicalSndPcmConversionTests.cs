// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks public physical SND/Xbox PCM conversion without whole encoded-file allocations.</summary>
public sealed class PhysicalSndPcmConversionTests
{
    /// <summary>Physical conversion preserves exact independent samples, creates parents and directly truncates prior output.</summary>
    /// <param name="snd">Whether the independently authored input is THUG2 PC SND rather than Xbox ADPCM.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PhysicalConversionWritesExactWaveAndDirectlyOverwrites(bool snd)
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, snd ? "effect.snd" : "effect.pcm");
        var packed = PackedSource(snd);
        await File.WriteAllBytesAsync(source, packed, TestContext.Current.CancellationToken);
        var output = Path.Combine(directory.Path, "nested", "output");
        var destination = Path.Combine(output, "effect.wav");
        var expected = ExpectedWave(snd);

        var first = ConvertPhysical(snd, source, output);

        Assert.True(first.Success, first.ErrorMessage);
        Assert.Equal(1, first.SamplesWritten);
        Assert.Equal(expected, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        AssertReleased(source);
        AssertReleased(destination);
        await File.WriteAllBytesAsync(destination, new byte[4096], TestContext.Current.CancellationToken);

        var second = ConvertPhysical(snd, source, output);

        Assert.True(second.Success, second.ErrorMessage);
        Assert.Equal(1, second.SamplesWritten);
        Assert.Equal(expected, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(packed, await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(output)));
        AssertReleased(source);
        AssertReleased(destination);
    }

    /// <summary>An input named .wav may be overwritten by its decoded output after the original input is retained.</summary>
    /// <param name="snd">Whether the packed same-path source uses SND rather than Xbox ADPCM.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PhysicalConversionAllowsIdenticalInputAndOutputPath(bool snd)
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, "same.wav");
        await File.WriteAllBytesAsync(source, PackedSource(snd), TestContext.Current.CancellationToken);

        var result = ConvertPhysical(snd, source, directory.Path);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(ExpectedWave(snd), await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        Assert.Equal(source, Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path)));
        AssertReleased(source);
    }

    /// <summary>A malformed late Xbox block is diagnosed before rate/writer admission and preserves any prior destination.</summary>
    /// <param name="priorDestination">Whether an independent sentinel already occupies the exact WAV destination.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidLateXboxHeaderPrecedesOutputAndPreservesPriorDestination(bool priorDestination)
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, "invalid.pcm");
        var packed = PackedSource(snd: false, blocks: 1025);
        // The independent 48-byte header precedes 1024 valid 36-byte blocks and one invalid final block.
        packed[48 + 1024 * 36 + 2] = 89;
        BinaryPrimitives.WriteInt32LittleEndian(packed.AsSpan(24), int.MaxValue);
        await File.WriteAllBytesAsync(source, packed, TestContext.Current.CancellationToken);
        var output = Path.Combine(directory.Path, "output");
        var destination = Path.Combine(output, "invalid.wav");
        byte[] previous = [0xA1, 0x6B, 0, 0xFF, 0x38];
        if (priorDestination)
        {
            Directory.CreateDirectory(output);
            await File.WriteAllBytesAsync(destination, previous, TestContext.Current.CancellationToken);
        }

        var result = XboxPcmDecoder.ConvertToWav(source, output);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal("Xbox ADPCM block 1024, channel 0 has invalid initial step index 89 (expected 0..88)",
            result.ErrorMessage);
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
        Assert.Equal(packed, await File.ReadAllBytesAsync(source, TestContext.Current.CancellationToken));
        AssertReleased(source);
    }

    /// <summary>Missing physical input preserves the existing file-not-found result without creating output parents.</summary>
    /// <param name="snd">Whether the missing input is submitted to the public SND rather than Xbox API.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingPhysicalInputDoesNotCreateOutput(bool snd)
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, snd ? "missing.snd" : "missing.pcm");
        var output = Path.Combine(directory.Path, "absent", "output");
        var expected = Assert.Throws<FileNotFoundException>(() => File.ReadAllBytes(source));

        var result = ConvertPhysical(snd, source, output);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(expected.Message, result.ErrorMessage);
        Assert.False(Directory.Exists(Path.Combine(directory.Path, "absent")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>A tiny data chunk followed by an opaque physical 8 MiB tail converts without a complete encoded allocation.</summary>
    /// <param name="snd">Whether the large physical input uses the SND decoded-RIFF-length discriminator.</param>
    /// <remarks>The input is authored with SetLength and only a tiny prefix and final byte. Setup, warmup and exact
    /// output assertions are outside the synchronous calling-thread allocation interval; no forced collection occurs.</remarks>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WarmedPhysicalConversionDoesNotAllocateCompleteOpaqueInput(bool snd)
    {
        using var directory = new AudioConversionTestDirectory();
        var source = Path.Combine(directory.Path, snd ? "large.snd" : "large.pcm");
        var prefix = PackedSource(snd);
        // SND must compare against the complete actual input: 16 MiB declared exceeds the actual 8 MiB.
        // Its decoded-byte field remains eight, exactly four times the two-byte declared packed data chunk.
        BinaryPrimitives.WriteUInt32LittleEndian(prefix.AsSpan(4), 16 * 1024 * 1024 - 8);
        await using (var input = new FileStream(source, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                         4096, FileOptions.Asynchronous))
        {
            input.SetLength(8 * 1024 * 1024);
            await input.WriteAsync(prefix, TestContext.Current.CancellationToken);
            input.Position = 8 * 1024 * 1024 - 1;
            await input.WriteAsync(new byte[] { 0xBC }, TestContext.Current.CancellationToken);
        }
        var warmOutput = Path.Combine(directory.Path, "warm");
        var expected = ExpectedWave(snd);
        var warm = ConvertPhysical(snd, source, warmOutput);
        Assert.True(warm.Success, warm.ErrorMessage);
        Assert.Equal(1, warm.SamplesWritten);
        Assert.Equal(expected, await File.ReadAllBytesAsync(Path.Combine(warmOutput, "large.wav"),
            TestContext.Current.CancellationToken));
        var output = Path.Combine(directory.Path, "measured");
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();

        var result = ConvertPhysical(snd, source, output);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.True(allocated < 2 * 1024 * 1024,
            $"Physical conversion allocated {allocated:N0} managed bytes for a tiny declared audio payload.");
        var destination = Path.Combine(output, "large.wav");
        Assert.Equal(expected, await File.ReadAllBytesAsync(destination, TestContext.Current.CancellationToken));
        Assert.Equal(8L * 1024 * 1024, new FileInfo(source).Length);
        AssertReleased(source);
        AssertReleased(destination);
    }

    /// <summary>Authors a small ordinary RIFF fixture without consulting a production parser or conversion helper.</summary>
    /// <param name="snd">Whether the file uses the SND PCM marker and two packed bytes.</param>
    /// <param name="blocks">The independently bounded Xbox block count, at most 1025 in this test class.</param>
    /// <returns>A complete two-byte SND or small mono Xbox encoded input.</returns>
    private static byte[] PackedSource(bool snd, int blocks = 1)
    {
        var dataOffset = snd ? 44 : 48;
        var dataLength = snd ? 2 : 36 * blocks;
        var source = new byte[dataOffset + dataLength];
        "RIFF"u8.CopyTo(source);
        BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(4), snd ? 44 : source.Length - 8);
        "WAVEfmt "u8.CopyTo(source.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(16), snd ? 16 : 20);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(20), snd ? (ushort)1 : (ushort)0x0069);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(22), 1);
        BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(24), 22050);
        BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(28), snd ? 8 : 12403);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(32), snd ? (ushort)2 : (ushort)36);
        BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(34), snd ? (ushort)16 : (ushort)4);
        if (snd)
        {
            source[44] = 0x01;
            source[45] = 0x24;
        }
        else
        {
            BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(36), 2);
            BinaryPrimitives.WriteUInt16LittleEndian(source.AsSpan(38), 64);
            for (var block = 0; block < blocks; block++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(source.AsSpan(48 + block * 36), 1234);
            }
        }
        "data"u8.CopyTo(source.AsSpan(dataOffset - 8));
        BinaryPrimitives.WriteInt32LittleEndian(source.AsSpan(dataOffset - 4), dataLength);
        return source;
    }

    /// <summary>Serializes independently stated sample integers through the existing exact WAV writer.</summary>
    /// <param name="snd">Whether to use the four SND samples or the constant 64-sample Xbox block.</param>
    /// <returns>The complete expected standard mono PCM WAV bytes.</returns>
    private static byte[] ExpectedWave(bool snd)
    {
        // SND low/high nibble order 1,0,4,2 yields 1,1,11,16 with the engine's index-before-step rule.
        // Xbox predictor 1234 with index zero and zero nibbles remains constant for all 64 samples.
        short[] samples = snd ? [1, 1, 11, 16] : Enumerable.Repeat((short)1234, 64).ToArray();
        using var wave = new MemoryStream();
        WaveExporter.WritePcm16(wave, 22050, 1, samples);
        return wave.ToArray();
    }

    /// <summary>Calls only the two public physical compatibility APIs under test.</summary>
    /// <param name="snd">Whether to call the SND decoder.</param>
    /// <param name="source">The original physical input path.</param>
    /// <param name="output">The physical destination directory.</param>
    /// <returns>The unchanged public conversion result.</returns>
    private static AudioConvertResult ConvertPhysical(bool snd, string source, string output) => snd
        ? Thug2PcSndDecoder.ConvertToWav(source, output)
        : XboxPcmDecoder.ConvertToWav(source, output);

    /// <summary>Proves a completed call left no source or output handle preventing exclusive access.</summary>
    /// <param name="path">The small fixture input or completed WAV output.</param>
    private static void AssertReleased(string path)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.True(input.CanRead);
    }
}
