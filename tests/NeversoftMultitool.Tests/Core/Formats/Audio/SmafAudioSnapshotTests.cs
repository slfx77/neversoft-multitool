using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Helpers;
using static NeversoftMultitool.Tests.Core.Formats.Audio.SmafFixture;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks portable SMAF adapter output and its existing two-file publication boundary using an authored score.</summary>
public sealed class SmafAudioSnapshotTests : IDisposable
{
    // The independent analytic-left C reference is also pinned by SmafPortableFmAnalyticTests.
    private const string ExpectedPcmSha256 = "84be64bed9117bc0c43a9bb88cee21686dec04605c111e222f8d48db2da26283";
    private readonly string _outputRoot;
    private readonly string _directory;

    /// <summary>Creates one uniquely owned synthetic directory beneath the checkout's ignored TestOutput folder.</summary>
    public SmafAudioSnapshotTests()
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
        _directory = Path.Combine(_outputRoot, "smaf-snapshot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_directory);
    }

    /// <summary>The real portable renderer reaches exact WAV bytes and a manifest retaining the same PCM and source hashes.</summary>
    [Fact]
    public void PortableAdapterPreservesAnalyticPcmAndManifestHashes()
    {
        var raw = CreateAnalyticScore();
        var sourcePath = WriteSource(raw);
        var output = Path.Combine(_directory, "rendered");

        var result = SmafAudio.ConvertToWav(new FileSystemAssetSource(sourcePath), "sound", output,
            TestContext.Current.CancellationToken);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(1, result.SamplesWritten);
        var wavPath = Path.Combine(output, "sound.wav");
        var jsonPath = Path.Combine(output, "sound.json");
        AssertAnalyticWave(wavPath);
        using var json = JsonDocument.Parse(File.ReadAllBytes(jsonPath));
        var manifest = json.RootElement;
        var sourceHash = Hash(raw);
        Assert.Equal(raw, manifest.GetProperty("originalSmaf").GetBytesFromBase64());
        Assert.Equal(sourceHash, manifest.GetProperty("sourceSha256").GetString());
        Assert.Equal(sourceHash, manifest.GetProperty("score").GetProperty("sha256").GetString());
        var render = manifest.GetProperty("render");
        Assert.Equal(1_640L, render.GetProperty("frames").GetInt64());
        Assert.Equal(1_256L, render.GetProperty("releaseFrames").GetInt64());
        Assert.Equal(ExpectedPcmSha256, render.GetProperty("pcmSha256").GetString());
        Assert.Equal(raw, File.ReadAllBytes(sourcePath));
        AssertOnlyOutputFiles(output, wavPath, jsonPath);
    }

    /// <summary>JSON publication failure retains the already-published complete WAV and leaves no owned temporary siblings.</summary>
    [Fact]
    public void FailedManifestPublicationRetainsTheEarlierCompleteWave()
    {
        var raw = CreateAnalyticScore();
        var sourcePath = WriteSource(raw);
        var output = Path.Combine(_directory, "partial-publication");
        Directory.CreateDirectory(output);
        var wavPath = Path.Combine(output, "sound.wav");
        File.WriteAllBytes(wavPath, [11, 22, 33]);
        var blockedManifest = Path.Combine(output, "sound.json");
        Directory.CreateDirectory(blockedManifest);
        var markerPath = Path.Combine(blockedManifest, "original.bin");
        byte[] marker = [71, 82, 93, 104];
        File.WriteAllBytes(markerPath, marker);

        var result = SmafAudio.ConvertToWav(new FileSystemAssetSource(sourcePath), "sound", output,
            TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(0, result.SamplesWritten);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        AssertAnalyticWave(wavPath);
        Assert.True(Directory.Exists(blockedManifest));
        Assert.Equal(marker, File.ReadAllBytes(markerPath));
        Assert.Equal(raw, File.ReadAllBytes(sourcePath));
        AssertOnlyOutputFiles(output, wavPath, markerPath);
    }

    /// <summary>Builds the existing short analytic-left score without invoking the production parser or renderer.</summary>
    /// <returns>The authored SMAF bytes used by the independently checked renderer fixture.</returns>
    private static byte[] CreateAnalyticScore() => Score(Track(1, Sequence(
        Control(0, 0), Control(7, 127), Control(10, 0),
        Direct(12, 32), Direct(11, 0), Direct(12, 0, 1), Nop())));

    /// <summary>Writes the source separately from output so its adjacent-original protection does not include prior exports.</summary>
    /// <param name="raw">The authored source bytes whose preservation is asserted after conversion.</param>
    /// <returns>The source file passed through the existing file-system asset adapter.</returns>
    private string WriteSource(byte[] raw)
    {
        var input = Path.Combine(_directory, "input");
        Directory.CreateDirectory(input);
        var path = Path.Combine(input, "sound.mmf");
        File.WriteAllBytes(path, raw);
        return path;
    }

    /// <summary>Checks literal 48 kHz stereo header fields and every PCM byte through the established independent digest.</summary>
    /// <param name="path">The published WAV file, including the release tail.</param>
    private static void AssertAnalyticWave(string path)
    {
        var wave = File.ReadAllBytes(path);
        Assert.Equal(6_604, wave.Length);
        var header = Convert.FromHexString(
            "52494646C419000057415645666D7420100000000100020080BB000000EE02000400100064617461A0190000");
        Assert.True(wave.AsSpan(0, 44).SequenceEqual(header));
        Assert.Equal(ExpectedPcmSha256, Hash(wave.AsSpan(44)));
    }

    /// <summary>Computes a digest independently from the adapter's snapshot and renderer manifest plumbing.</summary>
    /// <param name="bytes">The source bytes or published PCM bytes under comparison.</param>
    /// <returns>The lowercase SHA-256 digest.</returns>
    private static string Hash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    /// <summary>Checks every file beneath the bounded output directory, including unexpected transactional temporary files.</summary>
    /// <param name="directory">This test's output directory.</param>
    /// <param name="expected">The complete set of allowed published files and conflict markers.</param>
    private static void AssertOnlyOutputFiles(string directory, params string[] expected) => Assert.Equal(
        expected.Order(StringComparer.Ordinal),
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal));

    /// <summary>Removes only this instance's validated synthetic directory after source and output handles are closed.</summary>
    public void Dispose() => TestDirectoryCleanup.Delete(_directory, _outputRoot, "smaf-snapshot-");
}
