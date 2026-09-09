using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Managed CLI dispatch and publication tests; no native decoder or GUI is launched.</summary>
public sealed class WiiDspCliConversionTests
{
    [Fact]
    public void Execute_ExtensionlessDspReplacesExistingOutputWithExactAuthoredPcm()
    {
        using var fixture = new CompressedAudioCancellationDirectory();
        var input = Path.Combine(fixture.Path, "input");
        var output = Path.Combine(fixture.Path, "output");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        var source = Path.Combine(input, "transition");
        var encoded = WiiDspStreamingFixture.BuildTransitions(out var expectedPcm);
        File.WriteAllBytes(source, encoded);
        var destination = Path.Combine(output, "transition.wav");
        File.WriteAllBytes(destination, WiiDspStreamingFixture.ExpectedWave([123, -456], 8000));

        var result = AudioCommand.Execute(input, output, true, 11025,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, result);
        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expectedPcm), File.ReadAllBytes(destination));
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(destination, 32000, 1, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(encoded, File.ReadAllBytes(source));
        Assert.Equal(source, Assert.Single(Directory.EnumerateFiles(input)));
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFiles(output)));
        Assert.Empty(Directory.EnumerateDirectories(output));
    }

    [Fact]
    public void Execute_SameStemWaveDisambiguatesPhysicalDspAndPreservesBothInputsInPlace()
    {
        using var fixture = new CompressedAudioCancellationDirectory();
        var input = Path.Combine(fixture.Path, "input-and-output");
        Directory.CreateDirectory(input);
        var dspPath = Path.Combine(input, "same");
        var wavePath = Path.Combine(input, "same.wav");
        var encoded = WiiDspStreamingFixture.BuildTransitions(out var expectedPcm);
        var originalWave = WiiDspStreamingFixture.ExpectedWave([177, -233, 355], 8000);
        File.WriteAllBytes(dspPath, encoded);
        File.WriteAllBytes(wavePath, originalWave);

        var result = AudioCommand.Execute(input, input, true, 11025,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, result);
        // Pin the extensionless identity independently of the production planner.
        var dspOutput = Path.Combine(input, "same_0967115f.wav");
        var waveSuffix = Convert.ToHexString(SHA256.HashData("same.wav"u8.ToArray()))[..8]
            .ToLowerInvariant();
        var waveOutput = Path.Combine(input, $"same_{waveSuffix}.wav");
        Assert.Equal(WiiDspStreamingFixture.ExpectedWave(expectedPcm), File.ReadAllBytes(dspOutput));
        Assert.True(XmaRiffAudio.IsPcm16WaveFile(dspOutput, 32000, 1, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(originalWave, File.ReadAllBytes(waveOutput));
        Assert.Equal(encoded, File.ReadAllBytes(dspPath));
        Assert.Equal(originalWave, File.ReadAllBytes(wavePath));
        Assert.Equal(new[] { dspPath, wavePath, dspOutput, waveOutput }.Order(StringComparer.Ordinal),
            Directory.EnumerateFiles(input).Order(StringComparer.Ordinal));
        Assert.Empty(Directory.EnumerateDirectories(input));
    }

    [Fact]
    public void Execute_PreCanceledDspLeavesTheSourceAndExistingWaveUntouched()
    {
        using var fixture = new CompressedAudioCancellationDirectory();
        var input = Path.Combine(fixture.Path, "input");
        var output = Path.Combine(fixture.Path, "output");
        Directory.CreateDirectory(input);
        Directory.CreateDirectory(output);
        var encoded = WiiDspStreamingFixture.BuildTransitions(out _);
        var source = Path.Combine(input, "transition");
        File.WriteAllBytes(source, encoded);
        var destination = Path.Combine(output, "transition.wav");
        var originalWave = WiiDspStreamingFixture.ExpectedWave([123, -456], 8000);
        File.WriteAllBytes(destination, originalWave);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var failure = Assert.ThrowsAny<OperationCanceledException>(() => AudioCommand.Execute(
            input, output, true, 11025, cancellationToken: cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(encoded, File.ReadAllBytes(source));
        Assert.Equal(originalWave, File.ReadAllBytes(destination));
        Assert.Equal(source, Assert.Single(Directory.EnumerateFiles(input)));
        Assert.Equal(destination, Assert.Single(Directory.EnumerateFiles(output)));
        Assert.Empty(Directory.EnumerateDirectories(output));
    }
}