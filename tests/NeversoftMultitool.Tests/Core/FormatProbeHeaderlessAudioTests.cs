using System.Buffers.Binary;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats.Audio;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Checks public extensionless audio routing against the existing alignment, codec and precedence rules.</summary>
public sealed class FormatProbeHeaderlessAudioTests
{
    private static readonly short[] WaveSamples = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9];

    /// <summary>Aligned raw SPU, VAG and KVAG carriers retain the legacy extensionless fallback label.</summary>
    /// <param name="kind">The existing independent raw, VAGp or KVAG fixture source.</param>
    /// <param name="payloadBytes">The exact body size making the entire carrier 16-byte aligned.</param>
    [Theory]
    [InlineData("raw", 32)]
    [InlineData("vagp", 16)]
    [InlineData("kvag", 18)]
    public async Task AlignedLegacyCandidatesUseHeaderlessSpuFallback(string kind, int payloadBytes)
    {
        var token = TestContext.Current.CancellationToken;
        var data = await FixtureAsync(kind, payloadBytes, token);
        Assert.True(data.Length > 0 && data.Length % SpuAdpcm.BlockSize == 0);
        Assert.NotNull(VagDecoder.Probe(data));

        var result = await ProbeAsync(data, "voice", token);

        Assert.Equal(FormatProbe.FormatSupport.Supported, result.Support);
        Assert.Equal("Headerless SPU-ADPCM", result.FormatName);
    }

    /// <summary>Empty input, unaligned raw input and invalid tagged metadata preserve the existing rejection rule.</summary>
    /// <param name="defect">The independently malformed extent or tagged-header declaration.</param>
    [Theory]
    [InlineData("empty")]
    [InlineData("unaligned-raw")]
    [InlineData("truncated-vag")]
    [InlineData("invalid-kvag")]
    public async Task RejectedLegacyCandidatesRemainUnsupported(string defect)
    {
        var token = TestContext.Current.CancellationToken;
        byte[] data;
        switch (defect)
        {
            case "empty":
                data = [];
                break;
            case "unaligned-raw":
                data = await FixtureAsync("raw", 31, token);
                Assert.NotNull(VagDecoder.Probe(data));
                break;
            case "truncated-vag":
                data = await FixtureAsync("vagp", 16, token);
                BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12), 32);
                Assert.Null(VagDecoder.Probe(data));
                break;
            default:
                data = await FixtureAsync("kvag", 18, token);
                BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 19);
                Assert.Null(VagDecoder.Probe(data));
                break;
        }

        var result = await ProbeAsync(data, "voice", token);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("Unknown", result.FormatName);
        Assert.Equal("Unrecognized audio format: ", result.UnsupportedReason);
    }

    /// <summary>Valid tagged metadata cannot bypass the legacy alignment check on the complete physical carrier.</summary>
    /// <param name="kind">VAGp with a trailing byte or KVAG with a valid unaligned payload extent.</param>
    [Theory]
    [InlineData("vagp")]
    [InlineData("kvag")]
    public async Task UnalignedTaggedCarrierRemainsRejectedDespiteValidByteProbe(string kind)
    {
        var token = TestContext.Current.CancellationToken;
        var data = await FixtureAsync(kind, kind == "vagp" ? 16 : 17, token);
        if (kind == "vagp")
        {
            data = [.. data, 0];
        }
        Assert.NotEqual(0, data.Length % SpuAdpcm.BlockSize);
        Assert.NotNull(VagDecoder.Probe(data));

        var result = await ProbeAsync(data, "voice", token);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("Unknown", result.FormatName);
    }

    /// <summary>Raw frame headers retain the existing permissive byte-probe policy without inventing a new validation rule.</summary>
    [Fact]
    public async Task UnusualRawFrameHeadersKeepExistingLegacyAdmission()
    {
        var token = TestContext.Current.CancellationToken;
        var data = await FixtureAsync("raw", 32, token);
        data[0] = 0x5F;
        data[SpuAdpcm.BlockSize] = 0x5F;
        Assert.NotNull(VagDecoder.Probe(data));

        var result = await ProbeAsync(data, "voice", token);

        Assert.Equal(FormatProbe.FormatSupport.Supported, result.Support);
        Assert.Equal("Headerless SPU-ADPCM", result.FormatName);
    }

    /// <summary>An otherwise admitted aligned raw stream remains rejected when its extension is unknown.</summary>
    [Fact]
    public async Task UnknownExtensionPreventsHeaderlessFallback()
    {
        var token = TestContext.Current.CancellationToken;
        var data = await FixtureAsync("raw", 32, token);
        Assert.NotNull(VagDecoder.Probe(data));

        var result = await ProbeAsync(data, "voice.bin", token);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("Unknown", result.FormatName);
        Assert.Equal("Unrecognized audio format: .bin", result.UnsupportedReason);
    }

    /// <summary>RIFF/WAVE recognition rejects an aligned extensionless container before the permissive raw frame probe.</summary>
    [Fact]
    public async Task RiffWaveContainerWinsBeforeAlignedRawFallback()
    {
        var token = TestContext.Current.CancellationToken;
        var data = WiiDspStreamingFixture.ExpectedWave(WaveSamples);
        Assert.Equal(0, data.Length % SpuAdpcm.BlockSize);
        Assert.NotNull(VagDecoder.Probe(data));

        var result = await ProbeAsync(data, "wave", token);

        Assert.Equal(FormatProbe.FormatSupport.Unsupported, result.Support);
        Assert.Equal("Unknown", result.FormatName);
        Assert.Equal("RIFF/WAVE container with an unrecognized extension", result.UnsupportedReason);
    }

    /// <summary>Known format names preserve their existing route before the extensionless raw-SPU fallback.</summary>
    /// <param name="name">The existing VAG or ordinary WAV filename route.</param>
    /// <param name="support">The expected existing named-format support decision.</param>
    /// <param name="formatName">The named route's original diagnostic format name.</param>
    [Theory]
    [InlineData("voice.vag", FormatProbe.FormatSupport.Supported, "VAG Audio")]
    [InlineData("voice.wav", FormatProbe.FormatSupport.Unsupported, "WAV Audio")]
    public async Task NamedFormatsKeepTheirExistingPrecedence(string name, FormatProbe.FormatSupport support,
        string formatName)
    {
        var token = TestContext.Current.CancellationToken;
        var data = await FixtureAsync("raw", 32, token);
        Assert.NotNull(VagDecoder.Probe(data));

        var result = await ProbeAsync(data, name, token);

        Assert.Equal(support, result.Support);
        Assert.Equal(formatName, result.FormatName);
    }

    /// <summary>An aligned valid Nintendo DSP stream retains its original precedence over the permissive raw byte probe.</summary>
    [Fact]
    public async Task NintendoDspWinsBeforeHeaderlessSpuFallback()
    {
        var token = TestContext.Current.CancellationToken;
        var data = WiiDspStreamingFixture.BuildRepeated(28);
        Assert.Equal(0, data.Length % SpuAdpcm.BlockSize);
        Assert.NotNull(WiiDspAudio.Probe(data, token));
        Assert.NotNull(VagDecoder.Probe(data));

        var result = await ProbeAsync(data, "dsp-stream", token);

        Assert.Equal(FormatProbe.FormatSupport.Supported, result.Support);
        Assert.Equal("Nintendo DSP-ADPCM", result.FormatName);
    }

    /// <summary>Materializes only the existing independent fixture's tiny raw, VAG or KVAG carrier.</summary>
    /// <param name="kind">The existing source fixture kind.</param>
    /// <param name="payloadBytes">The bounded physical body extent.</param>
    /// <param name="token">The test cancellation token for the original fixture read.</param>
    /// <returns>The complete tiny original carrier without another format writer.</returns>
    private static async Task<byte[]> FixtureAsync(string kind, int payloadBytes, CancellationToken token)
    {
        await using var source = new VagConversionTestStream(kind, payloadBytes, maximumReadBytes: 3);
        var data = new byte[checked((int)source.Length)];
        await source.ReadExactlyAsync(data, token);
        return data;
    }

    /// <summary>Publishes one tiny fixture and exercises only the public audio-format routing API.</summary>
    /// <param name="data">The bounded original carrier.</param>
    /// <param name="name">Its exact extensionless or named-format route.</param>
    /// <param name="token">The test cancellation token for fixture publication.</param>
    /// <returns>The public format decision for that original physical fixture.</returns>
    private static async Task<FormatProbe.FormatProbeResult> ProbeAsync(byte[] data, string name,
        CancellationToken token)
    {
        using var directory = new AudioConversionTestDirectory();
        var path = Path.Combine(directory.Path, name);
        await File.WriteAllBytesAsync(path, data, token);
        return FormatProbe.ProbeAudio(path);
    }
}
