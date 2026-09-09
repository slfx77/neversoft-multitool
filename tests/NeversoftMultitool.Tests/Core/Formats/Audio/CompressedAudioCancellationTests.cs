using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Injected decoder tests: no ffmpeg, process launches, or native-codec fidelity claims.</summary>
public sealed class CompressedAudioCancellationTests
{
    [Theory]
    [InlineData("at3-path")]
    [InlineData("at3-path-stem")]
    [InlineData("at3-bytes")]
    [InlineData("handheld-at3")]
    [InlineData("late-path")]
    [InlineData("late-bytes")]
    [InlineData("dee-path")]
    [InlineData("dee-path-stem")]
    [InlineData("dee-bytes")]
    [InlineData("smo-path")]
    [InlineData("smo-path-stem")]
    [InlineData("smo-bytes")]
    [InlineData("pmf-path")]
    [InlineData("pmf-path-stem")]
    [InlineData("pmf-bytes")]
    public void PreCanceledAdapters_DoNotProbeAbsentInputsOrCreateOutputs(string route)
    {
        using var temp = new CompressedAudioCancellationDirectory();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        var missing = Path.Combine(temp.Path, "absent.at3");
        var output = Path.Combine(temp.Path, "not-created");

        var error = Assert.ThrowsAny<OperationCanceledException>(() =>
        {
            _ = route switch
            {
                "at3-path" => At3Decoder.ConvertToWav(missing, output, token),
                "at3-path-stem" => At3Decoder.ConvertToWav(missing, "converted", output, token),
                "at3-bytes" => At3Decoder.ConvertToWav([], "converted", output, token),
                "handheld-at3" => HandheldAudioFormatSupport.ConvertToWav("AT3", [], "converted", output, token),
                "late-path" => LatePlatformAudio.ConvertToWav(missing, "converted", output, token),
                "late-bytes" => LatePlatformAudio.ConvertToWav([], "sound.wav.ps3", "converted", output, token),
                "dee-path" => Thps4PcDeeAudio.ConvertToWav(missing, output, token),
                "dee-path-stem" => Thps4PcDeeAudio.ConvertToWav(missing, "converted", output, token),
                "dee-bytes" => Thps4PcDeeAudio.ConvertToWav([], "converted", output, token),
                "smo-path" => Thps4PcSmoAudio.ConvertToWav(missing, output, token),
                "smo-path-stem" => Thps4PcSmoAudio.ConvertToWav(missing, "converted", output, token),
                "smo-bytes" => Thps4PcSmoAudio.ConvertToWav([], "converted", output, token),
                "pmf-path" => PsmfAudioExtractor.ConvertToWav(missing, output, token),
                "pmf-path-stem" => PsmfAudioExtractor.ConvertToWav(missing, "converted", output, token),
                "pmf-bytes" => PsmfAudioExtractor.ConvertToWav([], "converted", output, token),
                _ => throw new InvalidOperationException($"Unexpected conversion route: {route}")
            };
        });

        Assert.Equal(token, error.CancellationToken);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreCanceledPmfDemux_DoesNotCreateOrReplaceTheOma(bool existingOutput)
    {
        using var temp = new CompressedAudioCancellationDirectory();
        var output = Path.Combine(temp.Path, "authored.oma");
        byte[] original = [1, 2, 3, 4];
        if (existingOutput)
        {
            File.WriteAllBytes(output, original);
        }

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var source = PsmfTestBuilder.Create(3, 568, true);

        Assert.ThrowsAny<OperationCanceledException>(() =>
            PsmfAudioExtractor.TryWriteOma(source, output, out _, out _, cancellation.Token));
        if (existingOutput)
        {
            Assert.Equal(original, File.ReadAllBytes(output));
        }
        else
        {
            Assert.False(File.Exists(output));
        }
    }

    internal static void AssertTranscoderCancellation(
        string directory, string outcome,
        [JetBrains.Annotations.InstantHandle] Func<AudioPcmTranscoder, CancellationToken, AudioConvertResult> convert)
    {
        using var cancellation = new CancellationTokenSource();
        var destination = Path.Combine(directory, "converted.wav");
        WavWriter.WritePcm16(destination, 8000, 1, [900, -1100, 1000, -800]);
        var original = File.ReadAllBytes(destination);
        var initialFiles = Directory.GetFiles(directory).Order(StringComparer.Ordinal).ToArray();
        var calls = 0;
        string? stagedInput = null;
        string? stagedOutput = null;
        CancellationToken received = CancellationToken.None;

        bool Transcode(string input, string output, out string error, CancellationToken token)
        {
            calls++;
            stagedInput = input;
            stagedOutput = output;
            received = token;
            File.WriteAllBytes(output, "partial decoder output"u8.ToArray());
            error = "ordinary decoder failure must not hide cancellation";
            cancellation.Cancel();
            if (outcome == "throw")
            {
                throw new OperationCanceledException(token);
            }

            return outcome == "return-true";
        }

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => convert(Transcode, cancellation.Token));
        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(cancellation.Token, received);
        Assert.Equal(1, calls);
        Assert.Equal(original, File.ReadAllBytes(destination));
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(destination, 8000, 1));
        Assert.NotNull(stagedInput);
        Assert.NotNull(stagedOutput);
        Assert.StartsWith(directory + Path.DirectorySeparatorChar, Path.GetFullPath(stagedInput),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        Assert.False(File.Exists(stagedOutput));
        Assert.Equal(initialFiles, Directory.GetFiles(directory).Order(StringComparer.Ordinal).ToArray());
    }
}

/// <summary>Every new cancellation artifact is a direct child of repository TestOutput owned by the test.</summary>
internal sealed class CompressedAudioCancellationDirectory : IDisposable
{
    private readonly string _directoryId;
    private readonly string _outputRoot;

    public CompressedAudioCancellationDirectory()
    {
        var root = FindRepositoryRoot();
        _outputRoot = System.IO.Path.GetFullPath(
            System.IO.Path.Combine(root, "TestOutput", "compressed-audio-cancellation"));
        _directoryId = Guid.NewGuid().ToString("N");
        Path = System.IO.Path.GetFullPath(System.IO.Path.Combine(_outputRoot, _directoryId));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Dispose()
    {
        DeleteOwnedDirectory();
    }

    private void DeleteOwnedDirectory()
    {
        var resolved = System.IO.Path.GetFullPath(Path);
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!Guid.TryParseExact(_directoryId, "N", out _)
            || !string.Equals(System.IO.Path.GetDirectoryName(resolved), _outputRoot, comparison)
            || !string.Equals(System.IO.Path.GetFileName(resolved), _directoryId, StringComparison.Ordinal)
            || !string.Equals(resolved, System.IO.Path.Combine(_outputRoot, _directoryId), comparison))
        {
            throw new InvalidOperationException(
                "Refusing to clean a path outside the exact owned TestOutput GUID child.");
        }

        if (!Directory.Exists(resolved))
        {
            return;
        }

        if ((File.GetAttributes(resolved) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidOperationException("Refusing recursive cleanup of a redirected test directory.");
        }

        Directory.Delete(resolved, true);
    }

    private static string FindRepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(System.IO.Path.Combine(directory.FullName, "NeversoftMultitool.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The source checkout root was not found.");
    }
}
