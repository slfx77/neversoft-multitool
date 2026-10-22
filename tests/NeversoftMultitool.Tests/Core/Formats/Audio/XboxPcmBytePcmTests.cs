using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Audio;
using XboxImaAdpcm = NeversoftMultitool.Core.Formats.Audio.XboxImaAdpcm;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies byte/prepared Xbox PCM conversion against the public decoder and existing exact WAV writer.</summary>
public sealed class XboxPcmBytePcmTests
{
    /// <summary>Varied mono/stereo blocks preserve complete WAV bytes across windows and ignore hostile partial tails.</summary>
    /// <param name="channels">One or two independently seeded channel lanes per block.</param>
    /// <param name="blocks">The number of complete blocks, including counts beyond multiple PCM windows.</param>
    /// <param name="tail">The ignored incomplete-block tail, filled with invalid header bytes.</param>
    [Theory]
    [InlineData(1, 1, 0)]
    [InlineData(1, 1, 35)]
    [InlineData(1, 513, 0)]
    [InlineData(1, 1025, 35)]
    [InlineData(2, 1, 0)]
    [InlineData(2, 1, 71)]
    [InlineData(2, 513, 0)]
    [InlineData(2, 1025, 71)]
    public void ByteConversionMatchesPublicDecodeAcrossWindowsAndIgnoredTails(int channels, int blocks, int tail)
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(blocks, channels, tail);
        var original = payload.ToArray();
        var expected = OriginalWave(payload);

        var result = XboxPcmDecoder.ConvertToWav(payload, "converted", directory.Path);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(directory.Path, "converted.wav")));
        Assert.Equal(original, payload);
        Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>A malformed header beyond multiple decode windows fails before creating or truncating any output.</summary>
    /// <param name="channels">The independently authored mono or stereo layout.</param>
    /// <param name="variant">Whether the late channel has a bad step, reserved byte or both.</param>
    [Theory]
    [InlineData(1, "step")]
    [InlineData(1, "reserved")]
    [InlineData(1, "both")]
    [InlineData(2, "step")]
    [InlineData(2, "reserved")]
    [InlineData(2, "both")]
    public void InvalidLateHeaderPrecedesWriterAdmissionAndPreservesPriorOutput(int channels, string variant)
    {
        const int blocks = 1025;
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(blocks, channels);
        Assert.True(RiffWaveReader.TryRead(payload, out var info));
        var header = info.DataOffset + (blocks - 1) * info.BlockAlign
            + (channels - 1) * 4;
        if (variant is "step" or "both")
        {
            payload[header + 2] = 89;
        }
        if (variant is "reserved" or "both")
        {
            payload[header + 3] = 0xA5;
        }
        // Stereo also has an invalid WAV byte rate; the complete ADPCM header error must still win.
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(24), int.MaxValue);
        var expected = variant == "reserved"
            ? $"Xbox ADPCM block {blocks - 1}, channel {channels - 1} has nonzero reserved byte 0xA5"
            : $"Xbox ADPCM block {blocks - 1}, channel {channels - 1} has invalid initial step index 89 (expected 0..88)";
        var decoderFailure = Assert.Throws<InvalidDataException>(() =>
            XboxImaAdpcm.Decode(payload.AsSpan(info.DataOffset, info.DataLength), channels));
        Assert.Equal(expected, decoderFailure.Message);
        var missingOutput = Path.Combine(directory.Path, "absent");

        var missingResult = XboxPcmDecoder.ConvertToWav(payload, "invalid", missingOutput);

        Assert.False(missingResult.Success);
        Assert.Equal(expected, missingResult.ErrorMessage);
        Assert.Equal(0, missingResult.SamplesWritten);
        Assert.False(Directory.Exists(missingOutput));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        var destination = Path.Combine(directory.Path, "invalid.wav");
        var previous = "previous complete output"u8.ToArray();
        File.WriteAllBytes(destination, previous);

        var existingResult = XboxPcmDecoder.ConvertToWav(payload, "invalid", directory.Path);

        Assert.False(existingResult.Success);
        Assert.Equal(expected, existingResult.ErrorMessage);
        Assert.Equal(0, existingResult.SamplesWritten);
        Assert.Equal(previous, File.ReadAllBytes(destination));
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path)));
    }

    /// <summary>Both operation entry points use prepared bytes while retaining an unopened unrelated original source.</summary>
    /// <param name="asynchronous">Whether the asynchronous operation handler is called.</param>
    /// <returns>Completion after exact output, immutable-input and source-bypass assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedOperationKeepsOriginalSourceUnopened(bool asynchronous)
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(513, 2, 17);
        var original = payload.ToArray();
        var expected = OriginalWave(payload);
        using var source = new WavePassThroughTestSource("prepared.pcm",
            () => throw new InvalidOperationException("Prepared Xbox PCM must not open its original source."),
            Path.Combine(directory.Path, "absent", "prepared.pcm"));
        var request = new AudioConversionRequest(source, source.EntryName, "PCM", directory.Path, "prepared")
        {
            Payload = payload
        };
        var token = TestContext.Current.CancellationToken;

        var result = asynchronous
            ? await new AudioConversionOperation().ExecuteAsync(request, token)
            : AudioConversionOperations.Execute(request, token);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(expected, await File.ReadAllBytesAsync(Path.Combine(directory.Path, "prepared.wav"), token));
        Assert.Equal(original, payload);
        Assert.Equal(0, source.Opens);
        Assert.Equal(0, source.Reads);
        Assert.False(source.Disposed);
        Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>The exact old writer's stereo byte-rate diagnostic occurs before any directory or target is changed.</summary>
    [Fact]
    public void StereoRateOverflowRetainsWriterDiagnosticBeforeOutput()
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(1, 2);
        BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(24), int.MaxValue);
        Assert.True(RiffWaveReader.TryRead(payload, out var info));
        var samples = XboxImaAdpcm.Decode(payload.AsSpan(info.DataOffset, info.DataLength), info.Channels);
        using var oracle = new MemoryStream();
        var expected = Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveExporter.WritePcm16(oracle, info.SampleRate, info.Channels, samples));
        var missing = Path.Combine(directory.Path, "absent");

        var missingResult = XboxPcmDecoder.ConvertToWav(payload, "rate", missing);

        Assert.False(missingResult.Success);
        Assert.Equal(expected.Message, missingResult.ErrorMessage);
        Assert.False(Directory.Exists(missing));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
        var destination = Path.Combine(directory.Path, "rate.wav");
        var previous = "retained old WAV"u8.ToArray();
        File.WriteAllBytes(destination, previous);

        var existingResult = XboxPcmDecoder.ConvertToWav(payload, "rate", directory.Path);

        Assert.False(existingResult.Success);
        Assert.Equal(expected.Message, existingResult.ErrorMessage);
        Assert.Equal(previous, File.ReadAllBytes(destination));
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path)));
    }

    /// <summary>Existing direct-output policy creates missing parents and overwrites/truncates the exact prior target.</summary>
    [Fact]
    public void ByteConversionCreatesParentsAndDirectlyOverwritesTarget()
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(3, 2, 17);
        var expected = OriginalWave(payload);
        var output = Path.Combine(directory.Path, "nested", "output");
        var destination = Path.Combine(output, "kept.name.wav");

        var first = XboxPcmDecoder.ConvertToWav(payload, "kept.name", output);

        Assert.True(first.Success, first.ErrorMessage);
        Assert.Equal(expected, File.ReadAllBytes(destination));
        File.WriteAllBytes(destination, new byte[4096]);

        var second = XboxPcmDecoder.ConvertToWav(payload, "kept.name", output);

        Assert.True(second.Success, second.ErrorMessage);
        Assert.Equal(1, second.SamplesWritten);
        Assert.Equal(expected, File.ReadAllBytes(destination));
        Assert.Equal(expected.Length, new FileInfo(destination).Length);
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(output)));
    }

    /// <summary>Valid input retains the direct File.Create failure message/result and leaves no stage artifact.</summary>
    [Fact]
    public void ValidInputRetainsDirectOutputFailure()
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(1, 1);
        var destination = Path.Combine(directory.Path, "blocked.wav");
        Directory.CreateDirectory(destination);
        Exception? expected = null;
        try
        {
            using var writer = File.Create(destination);
        }
        catch (Exception failure)
        {
            expected = failure;
        }
        Assert.NotNull(expected);

        var result = XboxPcmDecoder.ConvertToWav(payload, "blocked", directory.Path);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(expected.Message, result.ErrorMessage);
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    /// <summary>Reuses the independent RIFF fixture and authors varied channel predictors, valid indices and nibble payloads.</summary>
    /// <param name="blocks">The small exact number of complete blocks.</param>
    /// <param name="channels">One or two independent channel lanes.</param>
    /// <param name="tail">An optional incomplete block filled with invalid header bytes.</param>
    /// <returns>The encoded compatibility fixture, never a source/corpus acquisition.</returns>
    private static byte[] Payload(int blocks, int channels, int tail = 0)
    {
        using var source = new XboxPcmBlockTestStream(blocks, channels, tailBytes: tail, maximumReadBytes: 4096);
        var payload = new byte[checked((int)source.Length)];
        source.ReadExactly(payload);
        Assert.True(RiffWaveReader.TryRead(payload, out var info));
        for (var block = 0; block < blocks; block++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                var blockStart = info.DataOffset + block * info.BlockAlign;
                var offset = blockStart + channel * 4;
                BinaryPrimitives.WriteInt16LittleEndian(payload.AsSpan(offset), (short)((block * 71 + channel * 173) % 50000 - 25000));
                payload[offset + 2] = (byte)((block * 17 + channel * 23) % 89);
                payload[offset + 3] = 0;
                for (var index = 0; index < 32; index++)
                {
                    var payloadOffset = blockStart + 4 * channels + index / 4 * (4 * channels) + channel * 4 + index % 4;
                    payload[payloadOffset] = (byte)((block * 37 + channel * 71 + (index + 4) * 19) & 0xFF);
                }
            }
        }
        payload.AsSpan(info.DataOffset + blocks * info.BlockAlign, tail).Fill(byte.MaxValue);
        return payload;
    }

    /// <summary>Uses public sample decoding and the pinned exact-integer Shared writer as the complete-file parity oracle.</summary>
    /// <param name="payload">The small independently authored RIFF fixture.</param>
    /// <returns>The original public converter's expected complete output bytes.</returns>
    private static byte[] OriginalWave(byte[] payload)
    {
        Assert.True(RiffWaveReader.TryRead(payload, out var info));
        var samples = XboxImaAdpcm.Decode(payload.AsSpan(info.DataOffset, info.DataLength), info.Channels);
        using var wave = new MemoryStream();
        WaveExporter.WritePcm16(wave, info.SampleRate, info.Channels, samples);
        return wave.ToArray();
    }
}
