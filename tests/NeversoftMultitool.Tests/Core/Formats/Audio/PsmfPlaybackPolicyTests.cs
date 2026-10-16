// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks complete-source track admission independently from decoder availability and converted-clock assumptions.</summary>
public sealed class PsmfPlaybackPolicyTests
{
    /// <summary>Requirements preserve a genuinely absent soundtrack and require every present media kind without guessing decoder identities.</summary>
    /// <param name="audio">Whether the original complete source contains a soundtrack.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CompleteSourceRequiresAllAndOnlyItsPresentKinds(bool audio)
    {
        var inspection = PsmfPlaybackTestData.Inspect(audio);

        var requirements = PsmfPlaybackPolicy.GetRequirements(inspection);

        Assert.NotNull(requirements);
        Assert.Equal(audio ? 2 : 1, requirements.Tracks.Count);
        Assert.Single(requirements.Tracks, static track => track.Kind == DecodedMediaKind.Video);
        Assert.Equal(audio ? 1 : 0, requirements.Tracks.Count(static track => track.Kind == DecodedMediaKind.Audio));
        Assert.All(requirements.Tracks, static track =>
        {
            Assert.Null(track.NativeId);
            Assert.Null(track.Codec);
        });
    }

    /// <summary>Unsupported interpretation declines, while malformed original input keeps its exact useful diagnostic.</summary>
    [Fact]
    public void UnsupportedAndMalformedRemainDifferentOutcomes()
    {
        Assert.Null(PsmfPlaybackPolicy.GetRequirements(
            new PsmfPlaybackInspection(PsmfPlaybackState.Unsupported, "unknown revision", null, null, null)));

        var failure = Assert.Throws<InvalidDataException>(() => PsmfPlaybackPolicy.GetRequirements(
            new PsmfPlaybackInspection(PsmfPlaybackState.Malformed, "truncated original packet", null, null, null)));

        Assert.Contains("truncated original packet", failure.Message);
    }

    /// <summary>Native admission checks actual kinds without converting advertised support into proof that codec activation will succeed.</summary>
    /// <param name="audio">Whether both original and native inventories contain audio.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NativeInventoryAcceptsExactKindsEvenBeforeCodecActivation(bool audio)
    {
        var tracks = new List<DecodedMediaTrack> { PsmfPlaybackTestData.Native(DecodedMediaKind.Video, supported: false) };
        if (audio)
        {
            tracks.Add(PsmfPlaybackTestData.Native(DecodedMediaKind.Audio, supported: false));
        }

        Assert.True(PsmfPlaybackPolicy.MatchesNativeInventory(PsmfPlaybackTestData.Inspect(audio), tracks));
    }

    /// <summary>Missing, invented or additional native media kinds cannot qualify a lossy playback inventory.</summary>
    /// <param name="variant">The independently changed native inventory.</param>
    [Theory]
    [InlineData("missing-video")]
    [InlineData("missing-audio")]
    [InlineData("extra-video")]
    [InlineData("extra-audio")]
    [InlineData("unknown-kind")]
    [InlineData("invented-audio")]
    public void NativeInventoryRejectsMissingAndExtraKinds(string variant)
    {
        var hasOriginalAudio = variant != "invented-audio";
        var tracks = new List<DecodedMediaTrack>
        {
            PsmfPlaybackTestData.Native(DecodedMediaKind.Video),
            PsmfPlaybackTestData.Native(DecodedMediaKind.Audio)
        };
        switch (variant)
        {
            case "missing-video": tracks.RemoveAt(0); break;
            case "missing-audio": tracks.RemoveAt(1); break;
            case "extra-video": tracks.Add(PsmfPlaybackTestData.Native(DecodedMediaKind.Video)); break;
            case "extra-audio": tracks.Add(PsmfPlaybackTestData.Native(DecodedMediaKind.Audio)); break;
            case "unknown-kind": tracks.Add(PsmfPlaybackTestData.Native((DecodedMediaKind)99)); break;
            case "invented-audio": break;
            default: throw new ArgumentOutOfRangeException(nameof(variant));
        }

        Assert.False(PsmfPlaybackPolicy.MatchesNativeInventory(PsmfPlaybackTestData.Inspect(hasOriginalAudio), tracks));
    }

    /// <summary>A converted MP4 inventory must retain exactly the original media kinds using its expected output codecs.</summary>
    /// <param name="audio">Whether both source and output contain a soundtrack.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ConvertedInventoryAcceptsOnlyTheExpectedCompleteOutput(bool audio)
    {
        var tracks = new List<FfmpegMediaProbeTrack> { PsmfPlaybackTestData.Converted(0, "video", "h264") };
        if (audio)
        {
            tracks.Add(PsmfPlaybackTestData.Converted(1, "audio", "aac"));
        }

        Assert.True(PsmfPlaybackPolicy.MatchesConvertedInventory(PsmfPlaybackTestData.Inspect(audio), tracks));
    }

    /// <summary>Wrong codecs and missing, extra or nonmedia output streams do not count as faithful compatibility conversion.</summary>
    /// <param name="variant">The independently changed converted inventory.</param>
    [Theory]
    [InlineData("wrong-video-codec")]
    [InlineData("wrong-audio-codec")]
    [InlineData("missing-video")]
    [InlineData("missing-audio")]
    [InlineData("extra-video")]
    [InlineData("extra-audio")]
    [InlineData("nonmedia")]
    [InlineData("invented-audio")]
    public void ConvertedInventoryRejectsLossAndInventedStreams(string variant)
    {
        var hasOriginalAudio = variant != "invented-audio";
        var tracks = new List<FfmpegMediaProbeTrack>
        {
            PsmfPlaybackTestData.Converted(0, "video", "h264"),
            PsmfPlaybackTestData.Converted(1, "audio", "aac")
        };
        switch (variant)
        {
            case "wrong-video-codec": tracks[0] = tracks[0] with { CodecName = "mpeg4" }; break;
            case "wrong-audio-codec": tracks[1] = tracks[1] with { CodecName = "atrac3p" }; break;
            case "missing-video": tracks.RemoveAt(0); break;
            case "missing-audio": tracks.RemoveAt(1); break;
            case "extra-video": tracks.Add(PsmfPlaybackTestData.Converted(2, "video", "h264")); break;
            case "extra-audio": tracks.Add(PsmfPlaybackTestData.Converted(2, "audio", "aac")); break;
            case "nonmedia": tracks.Add(PsmfPlaybackTestData.Converted(2, "data", "bin_data")); break;
            case "invented-audio": break;
            default: throw new ArgumentOutOfRangeException(nameof(variant));
        }

        Assert.False(PsmfPlaybackPolicy.MatchesConvertedInventory(PsmfPlaybackTestData.Inspect(hasOriginalAudio), tracks));
    }
}
