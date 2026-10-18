// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Provides small independent NDS field layouts and literal PCM oracles without production exporters.</summary>
internal static class NdsAudioCommandStreamingFixtures
{
    /// <summary>Creates a tiny PCM8 SWAV, stereo PCM16 STRM or zero-nibble HWAS and its exact expected WAV.</summary>
    /// <param name="format">The source wave family whose existing field layout is exercised.</param>
    /// <returns>Owned encoded fixture and independently serialized expected PCM bytes.</returns>
    internal static (byte[] Input, byte[] Wave) Create(string format)
    {
        if (format == "SWAV")
        {
            var input = new byte[60];
            "SWAV"u8.CopyTo(input);
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(12), 16);
            "DATA"u8.CopyTo(input.AsSpan(16));
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(20), 28);
            input[25] = 1;
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(26), 22050);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(32), 2);
            new byte[] { 0, 1, 127, 128, 255, 129, 64, 192 }.CopyTo(input, 36);
            input.AsSpan(44).Fill(0xEE);
            return (input, Wave(22050, 1, [0, 256, 32512, -32768, -256, -32512, 16384, -16384]));
        }
        if (format == "STRM")
        {
            var input = new byte[92];
            "STRM"u8.CopyTo(input);
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(12), 16);
            "HEAD"u8.CopyTo(input.AsSpan(16));
            input[24] = 1;
            input[25] = 1;
            input[26] = 2;
            BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(28), 22050);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(36), 3);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(40), 80);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(44), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(48), 4);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(52), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(56), 2);
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(60), 1);
            short[] stored = [1000, -1000, 3000, -3000, 2000, 4000];
            for (var index = 0; index < stored.Length; index++)
            {
                BinaryPrimitives.WriteInt16LittleEndian(input.AsSpan(80 + 2 * index), stored[index]);
            }
            return (input, Wave(22050, 2, [1000, 3000, -1000, -3000, 2000, 4000]));
        }
        ArgumentOutOfRangeException.ThrowIfNotEqual(format, "HWAS");
        var hwas = new byte[1024];
        HwasHeader(5).CopyTo(hwas, 0);
        hwas.AsSpan(517).Fill(0x77);
        // At predictor/index zero, every zero nibble contributes step7 >>3 ==0, including authored resets.
        return (hwas, Wave(22019, 2, new short[10]));
    }

    /// <summary>Writes valid HWAS audio directly to disk through one reusable 64-KiB buffer.</summary>
    /// <param name="path">A new isolated source path owned by the test directory.</param>
    /// <param name="payloadBytes">Audio extent, required to be a positive multiple of 512 for exact stored-size identity.</param>
    /// <param name="token">Cancels between bounded source writes.</param>
    internal static void WriteSilentHwas(string path, int payloadBytes, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(payloadBytes);
        Assert.Equal(0, payloadBytes % 512);
        using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            64 * 1024, FileOptions.SequentialScan);
        output.Write(HwasHeader(payloadBytes));
        var buffer = new byte[64 * 1024];
        var remaining = payloadBytes;
        while (remaining != 0)
        {
            token.ThrowIfCancellationRequested();
            var count = Math.Min(buffer.Length, remaining);
            output.Write(buffer.AsSpan(0, count));
            remaining -= count;
        }
    }

    /// <summary>Checks a large silent WAV using a literal expected header and one fixed PCM verification window.</summary>
    /// <param name="path">The actual converted WAV opened exclusively after conversion completes.</param>
    /// <param name="encodedBytes">Original HWAS audio extent; each byte produces two PCM16 samples.</param>
    /// <param name="token">Cancels between bounded output reads.</param>
    internal static void AssertSilentWave(string path, int encodedBytes, CancellationToken token)
    {
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None,
            64 * 1024, FileOptions.SequentialScan);
        Assert.Equal(44 + encodedBytes * 4L, input.Length);
        Span<byte> header = stackalloc byte[44];
        input.ReadExactly(header);
        Assert.True(header.SequenceEqual(WaveHeader(22019, 2, encodedBytes * 4)));
        var buffer = new byte[64 * 1024];
        int count;
        while ((count = input.Read(buffer)) != 0)
        {
            token.ThrowIfCancellationRequested();
            Assert.Equal(-1, buffer.AsSpan(0, count).IndexOfAnyExcept((byte)0));
        }
    }

    /// <summary>Builds exact original HWAS size, stereo rate and power-of-two reset declarations.</summary>
    /// <param name="payloadBytes">Audio-bearing byte count, with stored extent rounded up to 512.</param>
    /// <returns>The complete independently specified 512-byte source header.</returns>
    private static byte[] HwasHeader(int payloadBytes)
    {
        var bytes = new byte[512];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, 0x68776173);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 4);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 22019);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(12), 2);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(20), (payloadBytes + 511) / 512 * 512);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), payloadBytes);
        return bytes;
    }

    /// <summary>Serializes the small literal PCM oracle without calling the production WAVE writer or decoder.</summary>
    /// <param name="rate">The independently known source sample rate.</param>
    /// <param name="channels">The original PCM channel count.</param>
    /// <param name="pcm">Literal signed interleaved samples.</param>
    /// <returns>Complete classic PCM16 RIFF bytes with no added loop metadata.</returns>
    private static byte[] Wave(int rate, int channels, short[] pcm)
    {
        var bytes = new byte[44 + pcm.Length * 2];
        WaveHeader(rate, channels, pcm.Length * 2).CopyTo(bytes, 0);
        for (var index = 0; index < pcm.Length; index++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(44 + 2 * index), pcm[index]);
        }
        return bytes;
    }

    /// <summary>Serializes only the fixed classic PCM16 RIFF header for independent small and streamed-output checks.</summary>
    /// <param name="rate">The authored source sample rate.</param>
    /// <param name="channels">The original number of interleaved PCM channels.</param>
    /// <param name="pcmBytes">The exact complete output PCM extent.</param>
    /// <returns>A 44-byte little-endian PCM16 header with no sampler-loop chunk.</returns>
    private static byte[] WaveHeader(int rate, int channels, int pcmBytes)
    {
        var bytes = new byte[44];
        "RIFF"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), 36 + pcmBytes);
        "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(20), 1);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(22), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), rate);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), rate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(32), (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(34), 16);
        "data"u8.CopyTo(bytes.AsSpan(36));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), pcmBytes);
        return bytes;
    }
}
