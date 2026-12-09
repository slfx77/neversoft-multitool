using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks XA provider admission, legacy raw fallback and retained ownership of the caller's prepared file.</summary>
public sealed class XaMediaDecoderProviderTests
{
    /// <summary>Original or prepared XA context admits complete bytes without taking ownership of the prepared file.</summary>
    /// <param name="kind">The complete mono-sector or raw-group representation.</param>
    [Theory]
    [InlineData("mono")]
    [InlineData("raw")]
    public async Task PreparedFileRemainsCallerOwnedAfterActualPcmRead(string kind)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, kind == "raw" ? "prepared.xa" : "prepared.bin");
        var data = XaPlaybackTestData.Create(kind);
        var expected = XaPlaybackTestData.Reference(data);
        await File.WriteAllBytesAsync(path, data, token);
        await using var decoder = await new XaMediaDecoderProvider().TryOpenAsync(
            new MediaDecoderInput(path, kind == "raw" ? "original.bin" : "ORIGINAL.XA"), token);
        Assert.NotNull(decoder);
        var track = Assert.Single(decoder.Description.Tracks);
        Assert.Equal(kind == "raw" ? "audio:xa:raw" : "audio:xa:channel:2", track.Id);
        var samples = new float[3 * expected.Channels];
        Assert.Equal(3, (await decoder.ReadAudioAsync(samples, token)).FrameCount);
        XaPlaybackTestData.AssertSamples(expected.Samples, samples, 0, expected.Channels);

        await decoder.DisposeAsync();

        Assert.True(File.Exists(path));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(data.Length, exclusive.Length);
    }

    /// <summary>Raw-group alignment does not cause unrelated prepared and original contexts to be captured by the XA provider.</summary>
    [Fact]
    public async Task NonXaPreparedAndOriginalContextsDeclineAlignedBytes()
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.bin");
        await File.WriteAllBytesAsync(path, XaPlaybackTestData.Create("raw"), token);

        Assert.Null(await new XaMediaDecoderProvider().TryOpenAsync(new MediaDecoderInput(path, "original.bin"), token));

        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(384, exclusive.Length);
    }

    /// <summary>
    ///     Malformed recognized input fails; unsupported coding, a changed sample rate or multiple channels declines; a
    ///     channel turning from mono to stereo plays as stereo; and legacy raw fallback remains admitted.
    /// </summary>
    /// <param name="scenario">One small recognized malformed, unsupported, unrelated or fallback fixture.</param>
    [Theory]
    [InlineData("unrelated")]
    [InlineData("malformed")]
    [InlineData("raw-fallback")]
    [InlineData("eight-bit")]
    [InlineData("reserved")]
    [InlineData("changed-rate")]
    [InlineData("mono-to-stereo")]
    [InlineData("multichannel")]
    public async Task AdmissionSeparatesCorruptionFromUnsupportedAndRawFallback(string scenario)
    {
        var token = TestContext.Current.CancellationToken;
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "prepared.bin");
        var data = AdmissionBytes(scenario);
        await File.WriteAllBytesAsync(path, data, token);
        var provider = new XaMediaDecoderProvider();
        var input = new MediaDecoderInput(path, "original.xa");
        if (scenario == "malformed")
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => provider.TryOpenAsync(input, token).AsTask());
        }
        else
        {
            await using var decoder = await provider.TryOpenAsync(input, token);
            if (scenario == "raw-fallback")
            {
                Assert.NotNull(decoder);
                Assert.Equal("audio:xa:raw", Assert.Single(decoder.Description.Tracks).Id);
                var expected = XaPlaybackTestData.Reference(data);
                var samples = new float[6];
                Assert.Equal(3, (await decoder.ReadAudioAsync(samples, token)).FrameCount);
                XaPlaybackTestData.AssertSamples(expected.Samples, samples, 0, 2);
            }
            else if (scenario == "mono-to-stereo")
            {
                Assert.NotNull(decoder);
                var track = Assert.Single(decoder.Description.Tracks);
                Assert.Equal((37800, 2), (track.Audio!.SampleRate, track.Audio.Channels));
                var expected = XaPlaybackTestData.Reference(data);
                Assert.Equal((37800, 2), (expected.SampleRate, expected.Channels));
                // The mono sector is spread to both sides, then the stereo sector follows.
                Assert.Equal(3 * XaDecoder.SamplesPerSector, expected.Samples.Length);
                var samples = new float[expected.Samples.Length];
                Assert.Equal(expected.Samples.Length / 2, (await decoder.ReadAudioAsync(samples, token)).FrameCount);
                XaPlaybackTestData.AssertSamples(expected.Samples, samples, 0, 2);
                for (var frame = 0; frame < XaDecoder.SamplesPerSector; frame++)
                {
                    Assert.Equal(samples[2 * frame], samples[2 * frame + 1]);
                }
                Assert.Contains(samples.AsSpan(0, 2 * XaDecoder.SamplesPerSector).ToArray(), sample => sample != 0);
            }
            else
            {
                Assert.Null(decoder);
            }
        }
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(data.Length, exclusive.Length);
    }

    /// <summary>Pre-canceled admission preserves its token before attempting to open an unavailable prepared path.</summary>
    [Fact]
    public async Task PreCanceledAdmissionDoesNotOpenMissingPath()
    {
        using var directory = new VideoConversionTestDirectory();
        var path = Path.Combine(directory.Path, "missing.xa");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new XaMediaDecoderProvider()
            .TryOpenAsync(new MediaDecoderInput(path, "original.xa"), cancellation.Token).AsTask());

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.False(File.Exists(path));
    }

    /// <summary>Creates bounded admission cases while retaining the original repeated-header and raw-size discriminators.</summary>
    /// <param name="scenario">The exact corruption or unsupported interpretation.</param>
    /// <returns>The complete original byte input.</returns>
    private static byte[] AdmissionBytes(string scenario)
    {
        if (scenario == "unrelated")
        {
            return new byte[127];
        }
        if (scenario == "multichannel")
        {
            return XaStreamConversionFixture.Create("multichannel");
        }
        var data = XaPlaybackTestData.Create("mono");
        if (scenario is "eight-bit" or "reserved" or "changed-rate" or "mono-to-stereo")
        {
            var coding = scenario switch
            {
                "eight-bit" => (byte)0x10,
                "reserved" => (byte)0x80,
                "changed-rate" => (byte)0x04,
                _ => (byte)0x01
            };
            data[XaStreamConversionFixture.SectorBytes + 3] = coding;
            data[XaStreamConversionFixture.SectorBytes + 7] = coding;
            return data;
        }
        if (scenario == "raw-fallback")
        {
            data = XaStreamConversionFixture.Join(data, data);
        }
        data[XaStreamConversionFixture.SectorBytes + 4] ^= 1;
        return data;
    }
}
