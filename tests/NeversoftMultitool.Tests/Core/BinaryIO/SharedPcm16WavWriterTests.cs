using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Tests.Helpers;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.BinaryIO;

/// <summary>Checks the NMT compatibility writer and Shared file API against exact bytes and existing preflight behavior.</summary>
public sealed class SharedPcm16WavWriterTests : IDisposable
{
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates one uniquely owned synthetic directory beneath the checkout's ignored TestOutput folder.</summary>
    public SharedPcm16WavWriterTests()
    {
        DirectoryInfo? repository = new(AppContext.BaseDirectory);
        while (repository != null && !File.Exists(Path.Combine(repository.FullName, "NeversoftMultitool.slnx")))
        {
            repository = repository.Parent;
        }
        if (repository == null)
        {
            throw new DirectoryNotFoundException("Cannot locate the NeversoftMultitool test checkout.");
        }
        _outputRoot = Path.Combine(repository.FullName, "TestOutput");
        _directory = Path.Combine(_outputRoot, "shared-pcm16-wave-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>Both file APIs create parents, overwrite directly, preserve signed samples and map finite inclusive loops.</summary>
    [Fact]
    public void FileApisProduceLiteralWaveBytesAndCloseTheirOwnedFiles()
    {
        short[] samples = [1, -1, short.MinValue, short.MaxValue];
        var original = samples.ToArray();
        var existing = Path.Combine(_directory, "existing.wav");
        var nested = Path.Combine(_directory, "created", "shared.wav");
        File.WriteAllBytes(existing, new byte[257]);

        WavWriter.WritePcm16(existing, 1_000, 1, samples, new Pcm16WavLoop(1, 3, 7));
        WaveExporter.WritePcm16(nested, 1_000, 1, samples, new Pcm16WaveLoop(1, 3, 7));

        var expected = Convert.FromHexString(
            "524946467000000057415645666D74201000000001000100E8030000D0070000020010006461746108000000" +
            "0100FFFF0080FF7F" +
            "736D706C3C000000000000000000000040420F003C000000000000000000000000000000" +
            "0100000000000000000000000000000001000000030000000000000007000000");
        Assert.Equal(expected, File.ReadAllBytes(existing));
        Assert.Equal(expected, File.ReadAllBytes(nested));
        Assert.Equal(original, samples);
        using var first = File.Open(existing, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        using var second = File.Open(nested, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(expected.Length, first.Length);
        Assert.Equal(expected.Length, second.Length);
        Assert.Equal(2, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories).Length);
    }

    /// <summary>Frame and format errors preserve the old messages and cannot create parents or replace existing output.</summary>
    [Fact]
    public void InvalidPayloadAndFormatLeaveAllDestinationsUntouched()
    {
        var frames = AssertPreflight(path =>
            WavWriter.WritePcm16(path, 44_100, 2, [1], new Pcm16WavLoop(3, 2, 0)),
            "samples", "Sample count 1 does not contain whole 2-channel PCM frames.");
        Assert.IsType<ArgumentException>(frames);
        var channels = AssertPreflight(path => WaveExporter.WritePcm16(path, 1, 32_768, []),
            "channels", "PCM16 channel count 32768 produces block alignment 65536, which exceeds the WAV 16-bit field.");
        Assert.IsType<ArgumentOutOfRangeException>(channels);
        var byteRate = AssertPreflight(path => WavWriter.WritePcm16(path, int.MaxValue, 2, []),
            "sampleRate", "Sample rate 2147483647 with block alignment 4 produces byte rate 8589934588, " +
            "which exceeds the WAV 32-bit field.");
        Assert.IsType<ArgumentOutOfRangeException>(byteRate);
    }

    /// <summary>Path, scalar, sample and loop admission keep their original ordering before any file is opened.</summary>
    [Fact]
    public void PathAndLoopValidationRetainOriginalOrderingAndInclusiveBounds()
    {
        Assert.Equal("outputPath", Assert.Throws<ArgumentNullException>(() =>
            WaveExporter.WritePcm16((string)null!, 0, 0, null!)).ParamName);
        Assert.Equal("outputPath", Assert.Throws<ArgumentException>(() =>
            WavWriter.WritePcm16(" ", 0, 0, null!)).ParamName);
        var path = Path.Combine(_directory, "never-created.wav");
        Assert.Equal("sampleRate", Assert.Throws<ArgumentOutOfRangeException>(() =>
            WavWriter.WritePcm16(path, 0, 0, null!)).ParamName);
        Assert.Equal("channels", Assert.Throws<ArgumentOutOfRangeException>(() =>
            WaveExporter.WritePcm16(path, 1, 0, null!)).ParamName);
        Assert.Equal("samples", Assert.Throws<ArgumentNullException>(() =>
            WavWriter.WritePcm16(path, 1, 1, null!)).ParamName);
        Assert.False(File.Exists(path));
        AssertPreflight(destination =>
            WaveExporter.WritePcm16(destination, 1, 32_768, [], new Pcm16WaveLoop(3, 2, 0)),
            "loop", "WAV sample loop start exceeds its inclusive end.");
        AssertPreflight(destination =>
            WavWriter.WritePcm16(destination, 44_100, 2, [1, -1, 2, -2], new Pcm16WavLoop(0, 2, 0)),
            "loop", "WAV sample loop end 2 is outside the 2-frame PCM payload.");
    }

    /// <summary>Runs one invalid file request against both an absent parent and an existing sentinel destination.</summary>
    /// <param name="write">The existing public file API with its invalid arguments already captured.</param>
    /// <param name="parameter">The original argument name expected from preflight.</param>
    /// <param name="message">The application-owned error text before the runtime adds its parameter suffix.</param>
    /// <returns>The original absent-destination error for exact exception-type assertions.</returns>
    private ArgumentException AssertPreflight(Action<string> write, string parameter, string message)
    {
        var absentParent = Path.Combine(_directory, "not-created");
        var absentPath = Path.Combine(absentParent, "invalid.wav");
        var existingPath = Path.Combine(_directory, "sentinel.wav");
        byte[] sentinel = [81, 82, 83, 84];
        File.WriteAllBytes(existingPath, sentinel);
        var absent = Assert.ThrowsAny<ArgumentException>(() => write(absentPath));
        var existing = Assert.ThrowsAny<ArgumentException>(() => write(existingPath));
        Assert.Equal(parameter, absent.ParamName);
        Assert.Equal(parameter, existing.ParamName);
        Assert.StartsWith(message, absent.Message);
        Assert.StartsWith(message, existing.Message);
        Assert.False(Directory.Exists(absentParent));
        Assert.Equal(sentinel, File.ReadAllBytes(existingPath));
        Assert.Equal(new[] { existingPath }, Directory.GetFiles(_directory, "*", SearchOption.AllDirectories));
        return absent;
    }

    /// <summary>Removes only this test instance's contained synthetic files after all stream handles close.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "shared-pcm16-wave-");
}
