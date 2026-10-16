// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Checks complete declared and observed stream inventories without promoting probing to codec or clock qualification.</summary>
public sealed class PsmfPlaybackInspectionTests
{
    /// <summary>Only matching complete inventories publish selected identities and validated optional ATRAC metadata.</summary>
    /// <param name="audio">Whether the source actually declares and carries audio.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MatchingDeclaredAndObservedInventoryIsEligible(bool audio)
    {
        var result = PsmfPlaybackTestData.Inspect(audio);

        Assert.Equal(PsmfPlaybackState.Eligible, result.State);
        Assert.Equal((byte)0xE0, result.VideoStreamId);
        Assert.Equal(audio ? (byte?)0 : null, result.PrivateStreamId);
        if (audio)
        {
            Assert.NotNull(result.Audio);
            Assert.True(result.Audio.HasAudio);
            Assert.Equal(1, result.Audio.FrameCount);
            Assert.Equal(44100, result.Audio.SampleRate);
            Assert.Equal(2, result.Audio.Channels);
        }
        else
        {
            Assert.Null(result.Audio);
        }
    }

    /// <summary>Length-delimited control packets do not manufacture audio or disturb original media occurrences.</summary>
    /// <param name="streamId">The original system, padding or private-control packet identifier.</param>
    [Theory]
    [InlineData((byte)0xBB)]
    [InlineData((byte)0xBE)]
    [InlineData((byte)0xBF)]
    public void NonmediaControlPacketsLeaveTheVideoOnlyInventoryIntact(byte streamId)
    {
        var bytes = PsmfPlaybackTestData.Container([PsmfPlaybackTestData.Declaration(0xE0)],
            PssPlaybackTestData.Packet(streamId, [1, 2, 3]), PsmfPlaybackTestData.Video());
        using var input = new MemoryStream(bytes, writable: false);

        var result = PsmfAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PsmfPlaybackState.Eligible, result.State);
        Assert.Equal((byte)0xE0, result.VideoStreamId);
        Assert.Null(result.Audio);
        Assert.True(input.CanRead);
    }

    /// <summary>Unknown, duplicate or incomplete inventories decline without publishing a misleading selected track.</summary>
    /// <param name="variant">The independent declaration, packet or codec inconsistency.</param>
    [Theory]
    [InlineData("revision")]
    [InlineData("directory-overlaps-stream")]
    [InlineData("duplicate-video")]
    [InlineData("duplicate-audio")]
    [InlineData("multiple-video")]
    [InlineData("multiple-audio")]
    [InlineData("missing-video")]
    [InlineData("missing-audio")]
    [InlineData("undeclared-video")]
    [InlineData("undeclared-audio")]
    [InlineData("private-id-mismatch")]
    [InlineData("channel-count-mismatch")]
    [InlineData("sample-rate-mismatch")]
    [InlineData("unsupported-private-codec")]
    [InlineData("mpeg-audio")]
    public void IncompleteOrUnsupportedInventoriesDoNotQualify(string variant)
    {
        var declarations = new List<byte[]> { PsmfPlaybackTestData.Declaration(0xE0), PsmfPlaybackTestData.Declaration(0xBD) };
        var packets = new List<byte[]> { PsmfPlaybackTestData.Video(), PsmfPlaybackTestData.Audio() };
        switch (variant)
        {
            case "duplicate-video": declarations.Add(PsmfPlaybackTestData.Declaration(0xE0)); break;
            case "duplicate-audio": declarations.Add(PsmfPlaybackTestData.Declaration(0xBD)); break;
            case "multiple-video":
                declarations.Add(PsmfPlaybackTestData.Declaration(0xE1));
                packets.Add(PsmfPlaybackTestData.Video(0xE1));
                break;
            case "multiple-audio":
                declarations.Add(PsmfPlaybackTestData.Declaration(0xBD, 1));
                packets.Add(PsmfPlaybackTestData.Audio(1));
                break;
            case "missing-video": packets.RemoveAt(0); break;
            case "missing-audio": packets.RemoveAt(1); break;
            case "undeclared-video": declarations.RemoveAt(0); break;
            case "undeclared-audio": declarations.RemoveAt(1); break;
            case "private-id-mismatch": declarations[1][1] = 1; break;
            case "channel-count-mismatch": declarations[1][14] = 1; break;
            case "sample-rate-mismatch": declarations[1][15] = 1; break;
            case "unsupported-private-codec":
                declarations[1][1] = 0xB0;
                packets[1] = PsmfPlaybackTestData.Audio(0xB0);
                break;
            case "mpeg-audio": packets.Add(PssPlaybackTestData.Pes(0xC0, [1], 90000)); break;
            case "revision":
            case "directory-overlaps-stream": break;
            default: throw new ArgumentOutOfRangeException(nameof(variant));
        }
        var bytes = PsmfPlaybackTestData.Container(declarations.ToArray(), packets.ToArray());
        if (variant == "revision")
        {
            bytes[7] = (byte)'3';
        }
        if (variant == "directory-overlaps-stream")
        {
            BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x80), 8);
        }
        using var input = new MemoryStream(bytes, writable: false);

        var result = PsmfAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PsmfPlaybackState.Unsupported, result.State);
        Assert.False(string.IsNullOrWhiteSpace(result.Diagnostic));
        Assert.Null(result.VideoStreamId);
        Assert.Null(result.PrivateStreamId);
        Assert.Null(result.Audio);
        Assert.True(input.CanRead);
    }

    /// <summary>Structural damage remains a malformed input result instead of a codec fallback.</summary>
    /// <param name="truncatePacket">Whether the declared final PES extent exceeds its bounded container.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DamagedPacketOrAtracFramingIsMalformed(bool truncatePacket)
    {
        var audio = truncatePacket ? PsmfPlaybackTestData.Audio()[..^1] :
            PsmfTimingTestData.Packet([0x0F, 0xD0, 0x28]);
        var bytes = PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xE0), PsmfPlaybackTestData.Declaration(0xBD)],
            PsmfPlaybackTestData.Video(), audio);
        using var input = new MemoryStream(bytes, writable: false);

        var result = PsmfAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);

        Assert.Equal(PsmfPlaybackState.Malformed, result.State);
        Assert.Null(result.Audio);
        Assert.True(input.CanRead);
    }

    /// <summary>A borrowed cursor's operational failure is never normalized into malformed or unsupported media.</summary>
    [Fact]
    public void InputFailurePreservesOriginalExceptionAndBorrowedOwnership()
    {
        var failure = new IOException("Authored original input failure.");
        using var input = new AudioRetirementTestStream(PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xE0)], PsmfPlaybackTestData.Video())) { ReadFailure = failure };

        var actual = Assert.Throws<IOException>(() => PsmfAudioExtractor.InspectForPlayback(input,
            TestContext.Current.CancellationToken));

        Assert.Same(failure, actual);
        Assert.False(input.Closed);
    }

    /// <summary>Precancellation preserves the exact caller token without reading or closing the original cursor.</summary>
    [Fact]
    public void PrecancellationPreservesTheCallerTokenAndCursor()
    {
        using var input = new MemoryStream(PsmfPlaybackTestData.Container(
            [PsmfPlaybackTestData.Declaration(0xE0)], PsmfPlaybackTestData.Video()), writable: false);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var failure = Assert.ThrowsAny<OperationCanceledException>(() =>
            PsmfAudioExtractor.InspectForPlayback(input, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Equal(0, input.Position);
        Assert.True(input.CanRead);
    }
}
