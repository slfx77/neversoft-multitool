using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Preserves the exact small mobile carriers used by the original probing tests.</summary>
internal static class MobileAudioTestFixtures
{
    /// <summary>The original MPEG-2 Layer III header for a 144-byte, 16 kHz stereo frame.</summary>
    private static readonly byte[] _mpegHeader = [0xff, 0xf3, 0x48, 0x64];

    /// <summary>The original final Vorbis packet carried by the end-of-stream page.</summary>
    private static readonly byte[] _finalVorbisPacket = [0];

    /// <summary>Creates the original MPEG frame whose opaque payload is filled with 0x45.</summary>
    /// <returns>A fresh independently mutable 144-byte frame.</returns>
    internal static byte[] MpegFrame()
    {
        var frame = Enumerable.Repeat((byte)0x45, 144).ToArray();
        _mpegHeader.CopyTo(frame, 0);
        return frame;
    }

    /// <summary>Creates the original three complete MPEG frames, with no recovery prefix or trailer.</summary>
    /// <returns>A fresh 432-byte stream describing 1728 stereo sample frames.</returns>
    internal static byte[] RawMp3()
    {
        var frame = MpegFrame();
        return frame.Concat(frame).Concat(frame).ToArray();
    }

    /// <summary>Creates the original bounded leading fragment with its fourth header byte changed to 0xaa.</summary>
    /// <returns>A fresh 93-byte fragment which is not itself a complete MPEG frame.</returns>
    internal static byte[] Mp3LeadingFragment()
    {
        var prefix = MpegFrame()[..93];
        prefix[3] = 0xaa;
        return prefix;
    }

    /// <summary>Creates the original recovered carrier containing a fragment, three complete frames and zero padding.</summary>
    /// <returns>A fresh 4499-byte carrier with exactly 93 leading bytes and 3974 trailing zero bytes.</returns>
    internal static byte[] RecoveredMp3() =>
        Mp3LeadingFragment().Concat(RawMp3()).Concat(new byte[3974]).ToArray();

    /// <summary>Creates the original AMR narrowband header and one complete 20 ms frame.</summary>
    /// <returns>A fresh 19-byte mono 8 kHz carrier with the original frame-quality bit.</returns>
    internal static byte[] Amr() => [.. "#!AMR\n"u8, 4, .. new byte[12]];

    /// <summary>Creates the original four-page Vorbis carrier with one complete stream and an 8000-sample EOS granule.</summary>
    /// <returns>A fresh mono 8 kHz carrier with the original page order, packets and CRC values.</returns>
    internal static byte[] Vorbis()
    {
        var id = new byte[30];
        id[0] = 1;
        "vorbis"u8.CopyTo(id.AsSpan(1));
        id[11] = 1;
        BinaryPrimitives.WriteInt32LittleEndian(id.AsSpan(12), 8000);
        id[28] = 0x86;
        id[29] = 1;
        return OggPage(id, 0, 2, 0)
            .Concat(OggPage("\u0003vorbis"u8.ToArray(), 1, 0, 0))
            .Concat(OggPage("\u0005vorbis"u8.ToArray(), 2, 0, 0))
            .Concat(OggPage(_finalVorbisPacket, 3, 4, 8000)).ToArray();
    }

    /// <summary>Wraps one original short packet in the existing single-lace Ogg page layout.</summary>
    /// <param name="packet">The complete packet; its length must fit one lacing byte.</param>
    /// <param name="sequence">The authored page sequence number.</param>
    /// <param name="flags">The original page flags, including BOS or EOS where applicable.</param>
    /// <param name="granule">The declared decoded sample position.</param>
    /// <returns>The original page bytes with the stream serial 123 and calculated checksum.</returns>
    /// <exception cref="OverflowException">The packet length cannot fit one lacing byte.</exception>
    internal static byte[] OggPage(byte[] packet, uint sequence, byte flags, long granule)
    {
        var page = new byte[28 + packet.Length];
        "OggS"u8.CopyTo(page);
        page[5] = flags;
        BinaryPrimitives.WriteInt64LittleEndian(page.AsSpan(6), granule);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(14), 123);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(18), sequence);
        page[26] = 1;
        page[27] = checked((byte)packet.Length);
        packet.CopyTo(page, 28);
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), MobileAudioFormatSupport.PageCrc(page));
        return page;
    }
}
