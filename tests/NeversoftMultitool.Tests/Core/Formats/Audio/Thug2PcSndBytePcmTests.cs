using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Qualifies the SND byte compatibility route against the retained public decoder and Shared WAV writer.</summary>
public sealed class Thug2PcSndBytePcmTests
{
    /// <summary>Varied nibbles preserve exact samples, header bytes and final odd-nibble trimming across windows.</summary>
    /// <param name="samples">Even or odd decoded count around multiple 32,768-sample window boundaries.</param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(32768)]
    [InlineData(32769)]
    [InlineData(65536)]
    [InlineData(65537)]
    [InlineData(98304)]
    [InlineData(98305)]
    public void ByteConversionMatchesPublicDecoderAndSharedWriter(int samples)
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(samples);
        var original = payload.ToArray();
        var expected = OriginalWave(payload, samples);

        var result = Thug2PcSndDecoder.ConvertToWav(payload, "converted", directory.Path);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        Assert.Equal(expected, File.ReadAllBytes(Path.Combine(directory.Path, "converted.wav")));
        Assert.Equal(original, payload);
        Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>Both actual operation entry points preserve supplied bytes without touching an unavailable original.</summary>
    /// <param name="asynchronous">Whether the asynchronous operation handler is called.</param>
    /// <returns>Completion after parity, unchanged-input and source-bypass assertions.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedOperationKeepsPayloadAndSourceOwnership(bool asynchronous)
    {
        const int samples = 65537;
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(samples);
        var original = payload.ToArray();
        var expected = OriginalWave(payload, samples);
        using var source = new WavePassThroughTestSource("prepared.snd",
            () => throw new InvalidOperationException("Prepared SND must not open its original source."),
            Path.Combine(directory.Path, "absent", "prepared.snd"));
        var request = new AudioConversionRequest(source, source.EntryName, "SND", directory.Path, "prepared")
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

    /// <summary>Existing stem, container and decoded-size failures precede directory or output creation.</summary>
    /// <param name="variant">The independently malformed admission condition.</param>
    [Theory]
    [InlineData("stem")]
    [InlineData("layout")]
    [InlineData("decoded-size")]
    public void InvalidInputDoesNotCreateOutputOrStage(string variant)
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(7);
        var output = Path.Combine(directory.Path, "absent");
        var stem = "invalid";
        string expected;
        switch (variant)
        {
            case "stem":
                stem = "../escape";
                expected = "Output stem must be a non-empty file-name stem without path components.";
                break;
            case "layout":
                payload[0] = 0;
                expected = "Not a RIFF/WAVE container with readable fmt and data chunks";
                break;
            default:
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(28), 12);
                expected = "Not a THUG2 PC SND payload: decoded byte count 12 does not match compressed length 4";
                break;
        }

        var result = Thug2PcSndDecoder.ConvertToWav(payload, stem, output);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(expected, result.ErrorMessage);
        Assert.False(Directory.Exists(output));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>One warmed synchronous conversion rejects a complete decoded-PCM allocation.</summary>
    /// <remarks>Input creation, warmup, assertions and immediate deletion are outside the measured calling-thread
    /// interval. This is a managed-allocation regression with a roughly two-MiB output, not a process-memory benchmark.</remarks>
    [Fact]
    public void WarmedByteConversionUsesLessThan512KiBOfManagedAllocations()
    {
        const int samples = 1_048_577;
        const long maximumAllocations = 512 * 1024;
        using var directory = new AudioConversionTestDirectory();
        var warm = Payload(65537);
        var payload = Payload(samples);
        var destination = Path.Combine(directory.Path, "measured.wav");
        Assert.True(Thug2PcSndDecoder.ConvertToWav(warm, "warm", directory.Path).Success);
        File.Delete(Path.Combine(directory.Path, "warm.wav"));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = Thug2PcSndDecoder.ConvertToWav(payload, "measured", directory.Path);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        try
        {
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.SamplesWritten);
            Assert.True(allocated < maximumAllocations, $"SND byte conversion allocated {allocated:N0} managed bytes.");
            using var wave = File.OpenRead(destination);
            Assert.Equal(44L + samples * sizeof(short), wave.Length);
            Span<byte> header = stackalloc byte[44];
            wave.ReadExactly(header);
            Assert.True(header[..4].SequenceEqual("RIFF"u8));
            Assert.Equal(22050, BinaryPrimitives.ReadInt32LittleEndian(header[24..]));
            Assert.Equal(samples * sizeof(short), BinaryPrimitives.ReadInt32LittleEndian(header[40..]));
        }
        finally
        {
            File.Delete(destination);
        }
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    /// <summary>A successful compatibility call creates missing parents and truncates the exact prior target.</summary>
    [Fact]
    public void SuccessfulConversionCreatesParentsAndDirectlyOverwritesTarget()
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(7);
        var expected = OriginalWave(payload, 7);
        var output = Path.Combine(directory.Path, "nested", "output");
        var destination = Path.Combine(output, "kept.name.wav");

        var first = Thug2PcSndDecoder.ConvertToWav(payload, "kept.name", output);

        Assert.True(first.Success, first.ErrorMessage);
        Assert.Equal(expected, File.ReadAllBytes(destination));
        File.WriteAllBytes(destination, new byte[4096]);

        var second = Thug2PcSndDecoder.ConvertToWav(payload, "kept.name", output);

        Assert.True(second.Success, second.ErrorMessage);
        Assert.Equal(1, second.SamplesWritten);
        Assert.Equal(expected, File.ReadAllBytes(destination));
        Assert.Equal(expected.Length, new FileInfo(destination).Length);
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(output)));
    }

    /// <summary>Valid input keeps the normal direct File.Create failure message and result without a stage.</summary>
    [Fact]
    public void ValidInputRetainsDirectOutputFailure()
    {
        using var directory = new AudioConversionTestDirectory();
        var payload = Payload(7);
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

        var result = Thug2PcSndDecoder.ConvertToWav(payload, "blocked", directory.Path);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.Equal(expected.Message, result.ErrorMessage);
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFileSystemEntries(directory.Path)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
    }

    /// <summary>Reuses the independent SND header fixture and varies every packed byte to expose decoder-state resets.</summary>
    /// <param name="samples">The exact independently authored mono sample count.</param>
    /// <returns>A small complete encoded fixture, allocated before any conversion measurement.</returns>
    private static byte[] Payload(int samples)
    {
        using var source = new Thug2PcSndTestStream(samples, maximumReadBytes: 4096);
        var payload = new byte[checked((int)source.Length)];
        source.ReadExactly(payload);
        for (var index = source.Header.Length; index < payload.Length; index++)
        {
            payload[index] = (byte)(((index - source.Header.Length) * 73 + 19) & 0xFF);
        }
        return payload;
    }

    /// <summary>Uses the unchanged public decoder and existing Shared exact-integer writer as the complete-file oracle.</summary>
    /// <param name="payload">The borrowed synthetic encoded fixture.</param>
    /// <param name="samples">Its independently specified even or odd decoded count.</param>
    /// <returns>The expected ordinary mono PCM WAV bytes for the small parity fixtures.</returns>
    private static byte[] OriginalWave(byte[] payload, int samples)
    {
        Assert.True(RiffWaveReader.TryRead(payload, out var info));
        var pcm = Thug2PcSndCodec.Decode(payload.AsSpan(info.DataOffset, info.DataLength), samples);
        using var wave = new MemoryStream();
        WaveExporter.WritePcm16(wave, info.SampleRate, 1, pcm);
        return wave.ToArray();
    }
}
