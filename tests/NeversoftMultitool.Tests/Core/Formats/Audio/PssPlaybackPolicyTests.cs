// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks the narrow source-proven PSS clock policy without mistaking ADS extraction support for playback parity.</summary>
public sealed class PssPlaybackPolicyTests
{
    /// <summary>The qualified engine envelope requires its private PCM interpretation as well as picture delivery.</summary>
    [Fact]
    public void QualifiedEnginePcmRequiresSelectedPrivateAudioAndVideo()
    {
        var requirements = PssPlaybackPolicy.GetRequirements(Qualified());

        Assert.NotNull(requirements);
        Assert.Equal(2, requirements.Tracks.Count);
        var audio = Assert.Single(requirements.Tracks, track => track.Kind == DecodedMediaKind.Audio);
        Assert.Equal("pss-ads-pcm16-engine-co-start-v1", audio.Codec);
        Assert.False(string.IsNullOrWhiteSpace(audio.NativeId));
        Assert.Single(requirements.Tracks, track => track.Kind == DecodedMediaKind.Video);
        Assert.False(requirements.IsSatisfiedBy(new MediaFileMetadata(TimeSpan.FromSeconds(1), 1, 1)));
    }

    /// <summary>Source packet timestamps do not override the engine's first decoded picture and PCM co-start policy.</summary>
    /// <param name="audioPts">A differing or absent first private packet timestamp.</param>
    /// <param name="videoPts">A differing or absent first picture packet timestamp.</param>
    [Theory]
    [InlineData(90000L, 3938L)]
    [InlineData(null, null)]
    public void CoStartQualificationDoesNotTreatPesPtsAsTheSampleZeroClock(long? audioPts, long? videoPts)
    {
        var inspection = Qualified() with
        {
            FirstAdsPresentationTimestamp90Khz = audioPts,
            FirstVideoPresentationTimestamp90Khz = videoPts
        };

        Assert.NotNull(PssPlaybackPolicy.GetRequirements(inspection));
    }

    /// <summary>A complete genuinely silent single-picture stream requires only video delivery.</summary>
    [Fact]
    public void AbsentAudioRequiresVideoWithoutInventingASoundtrack()
    {
        var requirements = PssPlaybackPolicy.GetRequirements(new PssPlaybackAudioInspection
        {
            State = PssPlaybackAudioState.Absent,
            FirstVideoStreamId = 0xE0
        });

        Assert.NotNull(requirements);
        Assert.Equal(DecodedMediaKind.Video, Assert.Single(requirements.Tracks).Kind);
    }

    /// <summary>Malformed selected data remains an input failure rather than an unsupported codec fallback.</summary>
    [Fact]
    public void MalformedInspectionPreservesItsDiagnosticAsAnInputFailure()
    {
        var failure = Assert.Throws<InvalidDataException>(() => PssPlaybackPolicy.GetRequirements(
            new PssPlaybackAudioInspection { State = PssPlaybackAudioState.Malformed, Diagnostic = "truncated ADS" }));

        Assert.Contains("truncated ADS", failure.Message);
    }

    /// <summary>Unproven clock, layout, and track combinations retain compatibility fallback rather than an approximate new playback path.</summary>
    /// <param name="variant">The unsupported source interpretation.</param>
    [Theory]
    [InlineData("unsupported-codec")]
    [InlineData("other-audio")]
    [InlineData("missing-metadata")]
    [InlineData("raw-prefix")]
    [InlineData("adpcm")]
    [InlineData("different-rate")]
    [InlineData("mono")]
    [InlineData("different-interleave")]
    [InlineData("other-audio-packets")]
    [InlineData("additional-private-stream")]
    [InlineData("additional-video-stream")]
    [InlineData("missing-private-id")]
    [InlineData("missing-video-id")]
    public void UnqualifiedSourceInterpretationsDecline(string variant)
    {
        var inspection = Qualified();
        inspection = variant switch
        {
            "unsupported-codec" => inspection with { State = PssPlaybackAudioState.UnsupportedAds },
            "other-audio" => inspection with { State = PssPlaybackAudioState.OtherAudio },
            "missing-metadata" => inspection with { Audio = null },
            "raw-prefix" => inspection with { HasEnginePrivatePrefix = false },
            "adpcm" => inspection with { OriginalAdsCodec = 0x10 },
            "different-rate" => inspection with { Audio = inspection.Audio! with { SampleRate = 44100 } },
            "mono" => inspection with { Audio = inspection.Audio! with { Channels = 1 } },
            "different-interleave" => inspection with { Audio = inspection.Audio! with { Interleave = 256 } },
            "other-audio-packets" => inspection with { HasOtherAudioLikePackets = true },
            "additional-private-stream" => inspection with { HasAdditionalPrivateAudioStreams = true },
            "additional-video-stream" => inspection with { HasAdditionalVideoStreams = true },
            "missing-private-id" => inspection with { SelectedPrivateStreamId = null },
            "missing-video-id" => inspection with { FirstVideoStreamId = null },
            _ => throw new ArgumentOutOfRangeException(nameof(variant))
        };

        Assert.Null(PssPlaybackPolicy.GetRequirements(inspection));
    }

    /// <summary>Creates an independently declared supported engine envelope with packet clocks that remain descriptive.</summary>
    /// <returns>The complete narrow playback qualification.</returns>
    private static PssPlaybackAudioInspection Qualified()
    {
        return new PssPlaybackAudioInspection
        {
            State = PssPlaybackAudioState.SupportedAds,
            Audio = new PssAudioExtractor.PssAudioProbeResult("ADS PCM16LE", 48000, 2, 512)
            {
                DurationSeconds = 1
            },
            OriginalAdsCodec = 1,
            SelectedPrivateStreamId = 0xA0,
            FirstVideoStreamId = 0xE0,
            HasEnginePrivatePrefix = true,
            FirstAdsPresentationTimestamp90Khz = 3938,
            FirstVideoPresentationTimestamp90Khz = 3938
        };
    }
}
