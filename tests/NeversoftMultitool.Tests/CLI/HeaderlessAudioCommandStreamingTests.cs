// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks extensionless audio through the actual command with independent samples and bounded input fixtures.</summary>
/// <param name="output">Records the warmed command's calling-thread allocation without claiming process memory.</param>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class HeaderlessAudioCommandStreamingTests(ITestOutputHelper output)
{
    /// <summary>Exact unchanged output names for the duplicate-stem command fixture.</summary>
    private static readonly string[] DuplicateOutputNames = ["same_0967115f.wav", "same_f15be53e.wav"];

    /// <summary>Raw low-first SPU nibbles retain exact mono samples, CLI accounting and the original default or override.</summary>
    /// <param name="overrideRate">Zero selects the original raw mono default.</param>
    /// <param name="expectedRate">The independently expected WAV rate.</param>
    [Theory]
    [InlineData(0, 22050)]
    [InlineData(11025, 11025)]
    public void RawMonoPreservesLiteralPcmAndRate(int overrideRate, int expectedRate)
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        var original = CreateMonoInput();
        var source = Path.Combine(input, "voice[mono]");
        File.WriteAllBytes(source, original);

        var result = RunCommand(input, destination, overrideRate);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Found 1 audio file(s) (1 detected as headerless audio)", result.Text, StringComparison.Ordinal);
        Assert.Contains("voice[mono]: OK", result.Text, StringComparison.Ordinal);
        Assert.Contains("Converted 1/1 files (1 WAV files, 0 failed) in ", result.Text, StringComparison.Ordinal);
        var wave = Assert.Single(Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Equal("voice[mono].wav", Path.GetFileName(wave));
        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(MonoSamples(), expectedRate), File.ReadAllBytes(wave));
        Assert.Equal(original, File.ReadAllBytes(source));
    }

    /// <summary>Alternating physical music chunks retain signed channel identity and the complete shared stereo timeline.</summary>
    /// <param name="overrideRate">Zero selects the original music default.</param>
    /// <param name="expectedRate">The independently expected stereo WAV rate.</param>
    [Theory]
    [InlineData(0, 48000)]
    [InlineData(32000, 32000)]
    public void StereoChunksPreservePolarityTimelineAndRate(int overrideRate, int expectedRate)
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        var source = Path.Combine(input, "music");
        WriteGeneratedInput(source, "stereo", 4L * VagConversionTestStream.StereoChunkBytes);
        var originalHash = HashExclusive(source);

        var result = RunCommand(input, destination, overrideRate);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("music: OK", result.Text, StringComparison.Ordinal);
        Assert.Contains("Converted 1/1 files (1 WAV files, 0 failed) in ", result.Text, StringComparison.Ordinal);
        var wave = Assert.Single(Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Equal("music.wav", Path.GetFileName(wave));
        using (var decoded = File.OpenRead(wave))
        {
            const int frames = 12288 * 28;
            AssertWaveHeader(decoded, expectedRate, 2, frames);
            // Filter zero and shift three yield +/-3584 or +/-512. The authored
            // envelope changes every hundred blocks; the second L/R pair starts at frame 172032.
            foreach (var frame in new[] { 0, 27, 28, 2799, 2800, 172031, 172032, frames - 1 })
            {
                var amplitude = frame / 28 / 100 % 2 == 0 ? (short)3584 : (short)512;
                AssertStereoFrame(decoded, frame, amplitude);
            }
        }
        Assert.Equal(originalHash, HashExclusive(source));
    }

    /// <summary>Extensionless and named originals sharing a stem keep their literal planned names and exact PCM.</summary>
    [Fact]
    public void DuplicateStemRetainsBothNamedOutputsAndAccounting()
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        var original = CreateMonoInput();
        File.WriteAllBytes(Path.Combine(input, "same"), original);
        File.WriteAllBytes(Path.Combine(input, "same.vag"), original);

        var result = RunCommand(input, destination, 0);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Found 2 audio file(s) (1 detected as headerless audio)", result.Text, StringComparison.Ordinal);
        Assert.Contains("Converted 2/2 files (2 WAV files, 0 failed) in ", result.Text, StringComparison.Ordinal);
        var expected = WiiDspStreamingFixture.ExpectedWave(MonoSamples(), 22050);
        Assert.Equal(DuplicateOutputNames,
            Directory.EnumerateFiles(destination).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(destination, "same_0967115f.wav")));
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(destination, "same_f15be53e.wav")));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(input, "same")));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(input, "same.vag")));
    }

    /// <summary>A complete DSP carrier also accepted by the permissive SPU probe retains DSP samples and its authored rate.</summary>
    [Fact]
    public void DspPrecedenceIgnoresSpuRateOverride()
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        var original = WiiDspStreamingFixture.BuildRepeated(28);
        Assert.NotNull(VagDecoder.Probe(original));
        File.WriteAllBytes(Path.Combine(input, "fallwater"), original);

        var result = RunCommand(input, destination, 12345);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("fallwater: OK", result.Text, StringComparison.Ordinal);
        Assert.Contains("Converted 1/1 files (1 WAV files, 0 failed) in ", result.Text, StringComparison.Ordinal);
        var expected = WiiDspStreamingFixture.ExpectedWave(Enumerable.Repeat((short)1, 28).ToArray());
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(destination, "fallwater.wav")));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(input, "fallwater")));
    }

    /// <summary>An unrelated invalid named candidate retains the failure exit while the headerless output remains successful.</summary>
    [Fact]
    public void PartialFailureRetainsHeaderlessOutputAndFailureExit()
    {
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var destination = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        File.WriteAllBytes(Path.Combine(input, "good"), CreateMonoInput());
        File.WriteAllBytes(Path.Combine(input, "bad.vag"), [0, 0, 0, 0]);

        var result = RunCommand(input, destination, 0);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("good: OK", result.Text, StringComparison.Ordinal);
        Assert.Contains("Converted 1/2 files (1 WAV files, 1 failed) in ", result.Text, StringComparison.Ordinal);
        var wave = Assert.Single(Directory.EnumerateFiles(destination, "*", SearchOption.AllDirectories));
        Assert.Equal("good.wav", Path.GetFileName(wave));
        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(MonoSamples(), 22050), File.ReadAllBytes(wave));
    }

    /// <summary>Detects complete encoded or PCM allocation in the real synchronous extensionless conversion caller.</summary>
    /// <remarks>The one-MiB carrier has a valid VAG header, avoiding the separate retained stereo-detector allocation.
    /// Fixture preparation, warmup, capture setup and streaming verification stay outside the measured interval.
    /// The 768-KiB ceiling is below either the encoded carrier or its approximately 3.5-MiB PCM output.
    /// This measures only the calling managed thread, not native allocations, other threads or peak working set.</remarks>
    [Fact]
    public void ExtensionlessCommandAvoidsCompleteEncodedAndPcmAllocations()
    {
        const int encodedBytes = 1024 * 1024;
        const int payloadBytes = encodedBytes - 48;
        const long maximumAllocations = 768 * 1024;
        using var directory = new AudioConversionTestDirectory();
        var input = Path.Combine(directory.Path, "input");
        var warmOutput = Path.Combine(directory.Path, "warm");
        var destination = Path.Combine(directory.Path, "output");
        Directory.CreateDirectory(input);
        var source = Path.Combine(input, "voice");
        WriteGeneratedInput(source, "vagp", payloadBytes);
        var originalHash = HashExclusive(source);
        var result = -1;
        long allocated = -1;

        var text = CliConsoleCapture.Run(() =>
        {
            Assert.Equal(0, AudioCommand.Execute(input, warmOutput, false, 0,
                cancellationToken: TestContext.Current.CancellationToken));
            var before = GC.GetAllocatedBytesForCurrentThread();
            result = AudioCommand.Execute(input, destination, false, 0,
                cancellationToken: TestContext.Current.CancellationToken);
            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        });

        output.WriteLine($"Warmed extensionless CLI allocated {allocated:N0} calling-thread managed bytes for " +
                         $"{encodedBytes:N0} encoded bytes and {payloadBytes / 16L * 28 * 2:N0} PCM bytes.");
        Assert.Equal(0, result);
        Assert.Contains("Converted 1/1 files (1 WAV files, 0 failed) in ", text, StringComparison.Ordinal);
        Assert.InRange(allocated, 0, maximumAllocations);
        AssertAlternatingMonoWave(Path.Combine(destination, "voice.wav"), payloadBytes / 16L * 28);
        Assert.Equal(encodedBytes, new FileInfo(source).Length);
        Assert.Equal(originalHash, HashExclusive(source));
    }

    /// <summary>Captures the actual synchronous CLI entry under the collection's shared console exclusion.</summary>
    /// <param name="input">The isolated original directory.</param>
    /// <param name="destination">The isolated output directory.</param>
    /// <param name="sampleRate">The unchanged CLI rate option.</param>
    /// <returns>The original exit code and captured command text.</returns>
    private static (int ExitCode, string Text) RunCommand(string input, string destination, int sampleRate)
    {
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = AudioCommand.Execute(input, destination, true, sampleRate,
            cancellationToken: TestContext.Current.CancellationToken));
        return (exitCode, text);
    }

    /// <summary>Builds two filter-zero, shift-twelve blocks with independently specified low-first nibble pairs.</summary>
    /// <returns>Thirty-two original bytes decoding to the literal samples in <see cref="MonoSamples"/>.</returns>
    private static byte[] CreateMonoInput()
    {
        var bytes = new byte[32];
        bytes[0] = 0x0C;
        bytes.AsSpan(2, 14).Fill(0x21);
        bytes[16] = 0x0C;
        bytes.AsSpan(18, 14).Fill(0x43);
        return bytes;
    }

    /// <summary>Returns the independently authored two-block PCM oracle without invoking any production decoder.</summary>
    /// <returns>Twenty-eight samples alternating one/two, then twenty-eight alternating three/four.</returns>
    private static short[] MonoSamples() =>
    [
        1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2,
        1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2, 1, 2,
        3, 4, 3, 4, 3, 4, 3, 4, 3, 4, 3, 4, 3, 4,
        3, 4, 3, 4, 3, 4, 3, 4, 3, 4, 3, 4, 3, 4
    ];

    /// <summary>Writes an existing independent virtual fixture in bounded chunks before any allocation interval.</summary>
    /// <param name="path">The isolated original destination.</param>
    /// <param name="kind">The existing VAG header or stereo fixture kind.</param>
    /// <param name="payloadBytes">The complete encoded body extent.</param>
    private static void WriteGeneratedInput(string path, string kind, long payloadBytes)
    {
        using var source = new VagConversionTestStream(kind, payloadBytes);
        using var destination = File.Create(path);
        source.CopyTo(destination, 65536);
    }

    /// <summary>Checks exact PCM16 framing, authored timing and complete output extent without reading a full payload.</summary>
    /// <param name="wave">The independently opened output, positioned at its beginning.</param>
    /// <param name="sampleRate">The expected playback rate.</param>
    /// <param name="channels">The expected channel count.</param>
    /// <param name="frames">The expected complete frame count.</param>
    private static void AssertWaveHeader(Stream wave, int sampleRate, int channels, long frames)
    {
        Span<byte> header = stackalloc byte[44];
        wave.ReadExactly(header);
        var pcmBytes = checked(frames * channels * sizeof(short));
        Assert.Equal(44 + pcmBytes, wave.Length);
        Assert.True(header[..4].SequenceEqual("RIFF"u8));
        Assert.Equal((uint)(36 + pcmBytes), BinaryPrimitives.ReadUInt32LittleEndian(header[4..]));
        Assert.True(header.Slice(8, 8).SequenceEqual("WAVEfmt "u8));
        Assert.Equal(16u, BinaryPrimitives.ReadUInt32LittleEndian(header[16..]));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(header[20..]));
        Assert.Equal((ushort)channels, BinaryPrimitives.ReadUInt16LittleEndian(header[22..]));
        Assert.Equal(sampleRate, BinaryPrimitives.ReadInt32LittleEndian(header[24..]));
        Assert.Equal(sampleRate * channels * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(header[28..]));
        Assert.Equal((ushort)(channels * sizeof(short)), BinaryPrimitives.ReadUInt16LittleEndian(header[32..]));
        Assert.Equal((ushort)16, BinaryPrimitives.ReadUInt16LittleEndian(header[34..]));
        Assert.True(header.Slice(36, 4).SequenceEqual("data"u8));
        Assert.Equal((uint)pcmBytes, BinaryPrimitives.ReadUInt32LittleEndian(header[40..]));
    }

    /// <summary>Reads one interleaved frame and checks independent opposite-polarity channel amplitudes.</summary>
    /// <param name="wave">The retained stereo WAV.</param>
    /// <param name="frame">The absolute PCM frame, including physical chunk boundaries.</param>
    /// <param name="amplitude">The independently expected positive left amplitude.</param>
    private static void AssertStereoFrame(Stream wave, long frame, short amplitude)
    {
        wave.Position = 44 + frame * 4;
        Span<byte> samples = stackalloc byte[4];
        wave.ReadExactly(samples);
        Assert.Equal(amplitude, BinaryPrimitives.ReadInt16LittleEndian(samples));
        Assert.Equal((short)-amplitude, BinaryPrimitives.ReadInt16LittleEndian(samples[2..]));
    }

    /// <summary>Verifies every generated mono sample after measurement using a fixed buffer and a closed-form nibble oracle.</summary>
    /// <param name="path">The measured command's actual output.</param>
    /// <param name="frames">The independent complete-block frame count.</param>
    private static void AssertAlternatingMonoWave(string path, long frames)
    {
        using var wave = File.OpenRead(path);
        AssertWaveHeader(wave, 32000, 1, frames);
        Span<byte> buffer = stackalloc byte[8192];
        long samples = 0;
        while (wave.Position < wave.Length)
        {
            var count = (int)Math.Min(buffer.Length, wave.Length - wave.Position);
            wave.ReadExactly(buffer[..count]);
            for (var offset = 0; offset < count; offset += sizeof(short))
            {
                Assert.Equal((short)(samples % 2 + 1), BinaryPrimitives.ReadInt16LittleEndian(buffer[offset..]));
                samples++;
            }
        }
        Assert.Equal(frames, samples);
    }

    /// <summary>Hashes the original with exclusive sharing after conversion, also checking that its cursor was retired.</summary>
    /// <param name="path">The unchanged original file.</param>
    /// <returns>The bounded SHA-256 digest.</returns>
    private static byte[] HashExclusive(string path)
    {
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        return SHA256.HashData(source);
    }
}
