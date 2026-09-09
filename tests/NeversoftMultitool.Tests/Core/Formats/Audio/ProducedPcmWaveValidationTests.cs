using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Strict decoder-output validation without launching ffmpeg or changing authored-input tolerance.</summary>
public sealed class ProducedPcmWaveValidationTests
{
    [Theory]
    [InlineData(8000, 1)]
    [InlineData(22050, 1)]
    [InlineData(44100, 2)]
    [InlineData(48000, 6)]
    [InlineData(192000, 2)]
    public void CanonicalPcm16WriterOutput_IsAccepted(int sampleRate, int channels)
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "output.wav");
        WavWriter.WritePcm16(path, sampleRate, channels, new short[channels * 3]);
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(path, sampleRate, channels, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void WriterSamplerChunkAfterData_IsAccepted()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "output.wav");
        WavWriter.WritePcm16(path, 44100, 2, [0, 1, 2, 3, 4, 5], new Pcm16WavLoop(0, 2, 0));
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(path, 44100, 2, cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(16)]
    [InlineData(18)]
    [InlineData(20)]
    public void CompleteExtraChunksAndPcmFormatExtension_AreAccepted(int formatSize)
    {
        var bytes = Wave(("JUNK", new byte[9001]), ("fmt ", Format(formatSize)),
            ("LIST", "INFO"u8.ToArray()), ("fact", new byte[4]), ("data", new byte[8]),
            ("JUNK", new byte[3]), ("smpl", new byte[36]));
        Assert.True(Validate(bytes)); // No fixed 8 KiB header-probe limit.
    }

    [Fact]
    public void TruncatedDataWithOtherwiseCorrectRiffSize_IsRejectedWithoutChangingAuthoredReader()
    {
        var bytes = Wave(("fmt ", Format()), ("data", new byte[8]));
        Array.Resize(ref bytes, bytes.Length - 4);
        SetRiffSize(bytes);
        Assert.True(RiffWaveReader.TryRead(bytes, out var authored));
        Assert.Equal(4, authored.DataLength); // Deliberate authored-input clamp remains.
        Assert.False(Validate(bytes));
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(4u)]
    [InlineData(40u)]
    [InlineData(48u)]
    [InlineData(uint.MaxValue)]
    public void IncorrectOrUnfinalizedRiffLength_IsRejected(uint riffSize)
    {
        var bytes = Wave(("fmt ", Format()), ("data", new byte[8]));
        Assert.Equal(44u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4)));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), riffSize);
        Assert.False(Validate(bytes));
    }

    [Fact]
    public void EveryTruncatedPrefix_IsRejected()
    {
        var complete = Wave(("JUNK", new byte[3]), ("fmt ", Format()), ("data", new byte[8]),
            ("JUNK", new byte[3]));
        for (var length = 0; length < complete.Length; length++)
        {
            Assert.False(Validate(complete[..length]));
        }
    }

    [Theory]
    [InlineData("missing-format")]
    [InlineData("missing-data")]
    [InlineData("data-before-format")]
    [InlineData("duplicate-format")]
    [InlineData("duplicate-data")]
    [InlineData("empty-data")]
    [InlineData("partial-sample")]
    [InlineData("partial-stereo-frame")]
    [InlineData("short-format")]
    [InlineData("single-extension-byte")]
    [InlineData("extension-overrun")]
    [InlineData("extension-underclaim")]
    public void IncompleteOrAmbiguousPcmLayout_IsRejected(string kind)
    {
        var format = Format();
        var bytes = kind switch
        {
            "missing-format" => Wave(("data", new byte[8])),
            "missing-data" => Wave(("fmt ", format)),
            "data-before-format" => Wave(("data", new byte[8]), ("fmt ", format)),
            "duplicate-format" => Wave(("fmt ", format), ("fmt ", format), ("data", new byte[8])),
            "duplicate-data" => Wave(("fmt ", format), ("data", new byte[4]), ("data", new byte[4])),
            "empty-data" => Wave(("fmt ", format), ("data", [])),
            "partial-sample" => Wave(("fmt ", format), ("data", new byte[3])),
            "partial-stereo-frame" => Wave(("fmt ", format), ("data", new byte[2])),
            "short-format" => Wave(("fmt ", format[..15]), ("data", new byte[8])),
            "single-extension-byte" => Wave(("fmt ", [.. format, 0]), ("data", new byte[8])),
            "extension-overrun" => Wave(("fmt ", [.. format, 4, 0]), ("data", new byte[8])),
            "extension-underclaim" => Wave(("fmt ", [.. format, 0, 0, 0, 0]), ("data", new byte[8])),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        Assert.False(Validate(bytes));
    }

    [Theory]
    [InlineData(0, 3u, 2)] // IEEE float, not PCM.
    [InlineData(0, 65534u, 2)] // Extensible was never accepted by this gate.
    [InlineData(2, 0u, 2)]
    [InlineData(2, 1u, 2)]
    [InlineData(4, 0u, 4)]
    [InlineData(4, 48000u, 4)]
    [InlineData(8, 0u, 4)]
    [InlineData(8, 176401u, 4)]
    [InlineData(12, 0u, 2)]
    [InlineData(12, 2u, 2)]
    [InlineData(14, 8u, 2)]
    [InlineData(14, 24u, 2)]
    public void InvalidPcmHeaderFields_AreRejected(int offset, uint value, int width)
    {
        var format = Format();
        if (width == 2)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(offset), (ushort)value);
        }
        else
        {
            BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(offset), value);
        }

        Assert.False(Validate(Wave(("fmt ", format), ("data", new byte[8]))));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(-1, 2)]
    [InlineData(44100, 0)]
    [InlineData(44100, -1)]
    [InlineData(44100, 32768)]
    [InlineData(int.MaxValue, 2)]
    public void InvalidExpectedLayout_IsRejected(int sampleRate, int channels)
    {
        Assert.False(Validate(Wave(("fmt ", Format()), ("data", new byte[8])), sampleRate, channels));
    }

    [Theory]
    [InlineData("RIFF", "AVI ")]
    [InlineData("RIFX", "WAVE")]
    [InlineData("RF64", "WAVE")]
    public void NonRiffWaveOutput_IsRejected(string signature, string form)
    {
        var bytes = Wave(("fmt ", Format()), ("data", new byte[8]));
        Encoding.ASCII.GetBytes(signature).CopyTo(bytes, 0);
        Encoding.ASCII.GetBytes(form).CopyTo(bytes, 8);
        Assert.False(Validate(bytes));
    }

    [Theory]
    [InlineData("partial-header")]
    [InlineData("oversized-chunk")]
    [InlineData("missing-odd-pad")]
    [InlineData("unclaimed-trailer")]
    public void CorruptTrailingChunkAfterData_IsRejected(string kind)
    {
        var bytes = Wave(("fmt ", Format()), ("data", new byte[8]));
        if (kind == "partial-header")
        {
            bytes = [.. bytes, 1, 2, 3];
        }
        else if (kind == "oversized-chunk")
        {
            bytes = [.. bytes, .. "JUNK"u8.ToArray(), 255, 255, 255, 255];
        }
        else if (kind == "missing-odd-pad")
        {
            bytes = [.. bytes, .. "JUNK"u8.ToArray(), 1, 0, 0, 0, 7];
        }
        else if (kind == "unclaimed-trailer")
        {
            bytes = [.. bytes, 0, 0];
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        if (kind != "unclaimed-trailer")
        {
            SetRiffSize(bytes);
        }

        Assert.True(RiffWaveReader.TryRead(bytes, out _)); // Authored reader stops at data.
        Assert.False(Validate(bytes));
    }

    [Fact]
    public void IncompleteDecoderOutput_DoesNotReplaceExistingDestination()
    {
        using var directory = new TempDirectory();
        var input = Path.Combine(directory.Path, "input.at3");
        File.WriteAllBytes(input, [1, 2, 3]);
        var destination = Path.Combine(directory.Path, "output.wav");
        WavWriter.WritePcm16(destination, 44100, 2, [1, 2, 3, 4]);
        var original = File.ReadAllBytes(destination);
        var damaged = Wave(("fmt ", Format()), ("data", new byte[8]));
        Array.Resize(ref damaged, damaged.Length - 4);
        SetRiffSize(damaged);
        string? staged = null;
        AudioPcmTranscoder transcoder = (inputPath, outputPath, out error, _) =>
        {
            Assert.Equal(input, inputPath);
            Assert.NotEqual(destination, outputPath);
            staged = outputPath;
            File.WriteAllBytes(outputPath, damaged);
            error = "";
            return true; // A successful child exit must not legitimize damaged output.
        };
        var result = StrictFfmpegAudioConverter.ConvertPath(input, "output", directory.Path, 44100, 2, "test", transcoder, TestContext.Current.CancellationToken);
        Assert.False(result.Success);
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.NotNull(staged);
        Assert.False(File.Exists(staged));
        Assert.Equal(2, Directory.GetFiles(directory.Path).Length);
    }

    [Fact]
    public void MissingDirectoryOrInvalidPath_ReturnFalse()
    {
        using var directory = new TempDirectory();
        Assert.False(XmaRiffAudio.IsPcm16WaveFile(Path.Combine(directory.Path, "missing.wav"), 44100, 2, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(XmaRiffAudio.IsPcm16WaveFile(directory.Path, 44100, 2, cancellationToken: TestContext.Current.CancellationToken));
        Assert.False(XmaRiffAudio.IsPcm16WaveFile("\0", 44100, 2, cancellationToken: TestContext.Current.CancellationToken));
    }

    private static bool Validate(byte[] data, int sampleRate = 44100, int channels = 2)
    {
        using var directory = new TempDirectory();
        var file = Path.Combine(directory.Path, "produced.wav");
        File.WriteAllBytes(file, data);
        return XmaRiffAudio.IsPcm16WaveFile(file, sampleRate, channels);
    }

    private static byte[] Format(int size = 16)
    {
        var format = new byte[size];
        BinaryPrimitives.WriteUInt16LittleEndian(format, 1);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(2), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(4), 44100);
        BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(8), 176400);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), 16);
        if (size >= 18)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(16), (ushort)(size - 18));
        }

        return format;
    }

    private static byte[] Wave(params (string Id, byte[] Data)[] chunks)
    {
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, true);
        writer.Write("RIFF"u8);
        writer.Write(0u);
        writer.Write("WAVE"u8);
        foreach (var (id, data) in chunks)
        {
            writer.Write(Encoding.ASCII.GetBytes(id));
            writer.Write((uint)data.Length);
            writer.Write(data);
            if ((data.Length & 1) != 0)
            {
                writer.Write((byte)0);
            }
        }

        var result = output.ToArray();
        SetRiffSize(result);
        return result;
    }

    private static void SetRiffSize(byte[] bytes)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), checked((uint)(bytes.Length - 8)));
    }

    private sealed class TempDirectory : IDisposable
    {
        private readonly CompressedAudioCancellationDirectory _directory = new();
        public string Path => _directory.Path;

        public void Dispose()
        {
            _directory.Dispose();
        }
    }
}