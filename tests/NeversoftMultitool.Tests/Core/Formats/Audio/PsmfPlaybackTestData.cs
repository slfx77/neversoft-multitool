// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Playback;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Authors bounded original PSMF declarations and packet inventories independently of the playback inspector.</summary>
internal static class PsmfPlaybackTestData
{
    /// <summary>Creates one original sixteen-byte stream-directory entry.</summary>
    /// <param name="streamId">The literal MPEG stream identifier.</param>
    /// <param name="channel">The literal private channel, or the video's substream byte.</param>
    /// <param name="channels">The original declared audio channel count.</param>
    /// <param name="rateCode">The original declared sample-rate code; two represents 44.1 kHz.</param>
    /// <returns>The independently authored directory bytes.</returns>
    internal static byte[] Declaration(byte streamId, byte channel = 0, byte channels = 2, byte rateCode = 2)
    {
        var entry = new byte[16];
        entry[0] = streamId;
        entry[1] = channel;
        entry[12] = 20;
        entry[13] = 15;
        entry[14] = channels;
        entry[15] = rateCode;
        return entry;
    }

    /// <summary>Wraps literal directory entries and complete packet bytes in the revision-0012 envelope.</summary>
    /// <param name="declarations">The complete original stream declarations.</param>
    /// <param name="packets">The complete packet sequence, without inferred stream identities.</param>
    /// <returns>A small exact-length container whose MPEG stream begins at offset 256.</returns>
    internal static byte[] Container(byte[][] declarations, params byte[][] packets)
    {
        var body = PssPlaybackTestData.Join(packets);
        var bytes = new byte[checked(256 + body.Length)];
        "PSMF0012"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), 256);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), checked((uint)body.Length));
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x80), checked((ushort)declarations.Length));
        for (var index = 0; index < declarations.Length; index++)
        {
            declarations[index].CopyTo(bytes, checked(0x82 + index * 16));
        }
        body.CopyTo(bytes, 256);
        return bytes;
    }

    /// <summary>Creates a complete video packet with a bounded nonempty elementary payload.</summary>
    /// <param name="streamId">The original AVC video occurrence.</param>
    /// <returns>The literal MPEG-2 PES envelope, without asserting that its dummy picture is decodable.</returns>
    internal static byte[] Video(byte streamId = 0xE0) =>
        PssPlaybackTestData.Pes(streamId, [0, 0, 1, 9], 90000);

    /// <summary>Creates a complete private ATRAC packet using the existing independently authored frame layout.</summary>
    /// <param name="channel">The original private channel.</param>
    /// <returns>One complete private packet whose timestamp does not establish its decoded presentation origin.</returns>
    internal static byte[] Audio(byte channel = 0) => PsmfTimingTestData.Packet(
        PsmfTimingTestData.Frame(), channel, 2, PsmfTimingTestData.Timestamp(85820, 2));

    /// <summary>Obtains a qualification through the real original-container inspector.</summary>
    /// <param name="audio">Whether both declared and observed inventories contain a soundtrack.</param>
    /// <returns>The actual inspector result for the independently authored source.</returns>
    internal static PsmfPlaybackInspection Inspect(bool audio)
    {
        var bytes = audio
            ? Container([Declaration(0xE0), Declaration(0xBD)], Video(), Audio())
            : Container([Declaration(0xE0)], Video());
        using var input = new MemoryStream(bytes, writable: false);
        return PsmfAudioExtractor.InspectForPlayback(input, TestContext.Current.CancellationToken);
    }

    /// <summary>Creates a recognized native track without implying that its codec will successfully open.</summary>
    /// <param name="kind">The original media category.</param>
    /// <param name="supported">Whether the reporting decoder initially advertises support.</param>
    /// <returns>The complete native inventory item.</returns>
    internal static DecodedMediaTrack Native(DecodedMediaKind kind, bool supported = true) =>
        new(kind.ToString(), kind, "native-codec", supported);

    /// <summary>Creates one ffprobe inventory item, retaining nonmedia categories for rejection checks.</summary>
    /// <param name="index">The original absolute stream slot.</param>
    /// <param name="type">The literal reported category.</param>
    /// <param name="codec">The literal reported codec.</param>
    /// <returns>The unchanged minimal probe item.</returns>
    internal static FfmpegMediaProbeTrack Converted(int index, string? type, string? codec) =>
        new(index, type, codec, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null);
}
