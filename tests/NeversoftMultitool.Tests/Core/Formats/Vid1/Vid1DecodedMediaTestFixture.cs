using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Vid1;
using NeversoftMultitool.Tests.Core.Formats.Video;
using Slfx77.Multitool.Media.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Vid1;

/// <summary>Reuses portable VID1 encoders and supplies analytical PCM without invoking an external audio decoder.</summary>
internal static class Vid1DecodedMediaTestFixture
{
    /// <summary>Encodes references and B-frames whose presentation order differs from their stored order.</summary>
    internal static byte[] MixedVideo() => Vid1VideoTestBuilder.CreateVideoVid1(16, 16, frames:
    [
        new(0x2107, 0), new(0x4014, 1), new(0x8046, 2),
        new(0x2107, 0), new(0x8046, 2), new(0x4014, 1)
    ]);

    /// <summary>Encodes the requested number of independently decodable gray frames at thirty frames per second.</summary>
    internal static byte[] IntraVideo(int count = 12) => Vid1VideoTestBuilder.CreateVideoVid1(16, 16,
        frameRateNumerator: 30, frameRateDenominator: 1,
        frames: Enumerable.Range(0, count).Select(static _ => new Vid1SyntheticVideoFrameSpec(
            0x20FF, IntraDcThresholdIndex: 7, Quantizer: 31, CodedPayload: [0x8C, 0, 0, 0])).ToArray());

    /// <summary>Asserts that the synthetic bytes parse and retains their original filename variant context.</summary>
    internal static Vid1VideoFile Parse(byte[] bytes, string name = "atvi.vid")
    {
        Assert.True(Vid1VideoFile.TryParse(bytes, name, out var file, out var error), error);
        return Assert.IsType<Vid1VideoFile>(file);
    }

    /// <summary>Collects the small synthetic reference sequence in the original provider's presentation order.</summary>
    internal static List<Vid1DecodedBgraFrame> LegacyFrames(Vid1VideoFile file, Vid1DecoderOptions options)
    {
        var provider = new Vid1BgraPresentationFrameProvider(file, enableSeekAnchors: true, options);
        var frames = new List<Vid1DecodedBgraFrame>();
        while (provider.DecodeNextFrame(TestContext.Current.CancellationToken) is { } frame)
        {
            frames.Add(frame);
        }

        return frames;
    }

    /// <summary>Encodes left=n and right=-n PCM16 samples at 1000 Hz, independently of production conversion.</summary>
    internal static PcmStreamAudioSource PcmRamp(int frames = 1000)
    {
        var pcm = new byte[frames * 4];
        for (var frame = 0; frame < frames; frame++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(frame * 4), checked((short)frame));
            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(frame * 4 + 2), checked((short)-frame));
        }

        return new PcmStreamAudioSource(new MemoryStream(pcm, writable: false), 1000, 2,
            PcmSampleEncoding.Signed16LittleEndian, pcm.LongLength);
    }

}
