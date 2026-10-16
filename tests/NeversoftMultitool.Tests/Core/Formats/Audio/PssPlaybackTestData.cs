// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Authors small PES envelopes around existing independent ADS fixtures for playback admission checks.</summary>
internal static class PssPlaybackTestData
{
    /// <summary>Writes one length-delimited MPEG packet without interpreting the supplied payload.</summary>
    /// <param name="streamId">The literal MPEG stream identifier.</param>
    /// <param name="payload">At most 65,535 bytes following the packet-length field.</param>
    /// <returns>The independent start-code, length, and payload fixture.</returns>
    internal static byte[] Packet(byte streamId, ReadOnlySpan<byte> payload)
    {
        var bytes = new byte[checked(6 + payload.Length)];
        bytes[2] = 1;
        bytes[3] = streamId;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), checked((ushort)payload.Length));
        payload.CopyTo(bytes.AsSpan(6));
        return bytes;
    }

    /// <summary>Builds an MPEG-2 PES packet with a literal optional PTS and optional matching DTS field.</summary>
    /// <param name="streamId">The original video or private MPEG stream identity.</param>
    /// <param name="payload">The elementary or private payload following the complete optional header.</param>
    /// <param name="timestamp">The original unsigned 33-bit, 90 kHz PTS, or null for a header without PTS.</param>
    /// <param name="includeDts">Whether a second valid timestamp field follows the PTS.</param>
    /// <returns>The complete independently authored bounded PES packet.</returns>
    internal static byte[] Pes(byte streamId, ReadOnlySpan<byte> payload, long? timestamp, bool includeDts = false)
    {
        var headerBytes = 0;
        byte flags = 0;
        if (timestamp is not null)
        {
            headerBytes = includeDts ? 10 : 5;
            flags = includeDts ? (byte)0xC0 : (byte)0x80;
        }
        var packet = new byte[3 + headerBytes + payload.Length];
        packet[0] = 0x83;
        packet[1] = flags;
        packet[2] = (byte)headerBytes;
        if (timestamp is { } value)
        {
            WriteTimestamp(packet.AsSpan(3, 5), value, includeDts ? 3 : 2);
            if (includeDts)
            {
                WriteTimestamp(packet.AsSpan(8, 5), value, 1);
            }
        }
        payload.CopyTo(packet.AsSpan(3 + headerBytes));
        return Packet(streamId, packet);
    }

    /// <summary>Wraps original ADS bytes with the existing private-stream identity prefix and a PES header.</summary>
    /// <param name="ads">The independent ADS fragment, including its header only when authored by the caller.</param>
    /// <param name="timestamp">The original packet PTS, or null.</param>
    /// <param name="streamId">The A0–AF native private identity.</param>
    /// <param name="enginePrefix">Whether FF precedes the native ID at the declared PES payload boundary.</param>
    /// <returns>The complete private PES fixture.</returns>
    internal static byte[] Private(ReadOnlySpan<byte> ads, long? timestamp, byte streamId = 0xA0, bool enginePrefix = false)
    {
        if (enginePrefix)
        {
            return EnginePrivate(ads, timestamp, streamId);
        }
        var payload = new byte[3 + ads.Length];
        payload[0] = streamId;
        ads.CopyTo(payload.AsSpan(3));
        return Pes(0xBD, payload, timestamp);
    }

    /// <summary>Writes the source engine's FF/native-ID/00/00 private prefix at the declared PES payload boundary.</summary>
    /// <param name="ads">The original independently authored ADS header or continuation fragment.</param>
    /// <param name="timestamp">The packet PTS candidate, or null without inventing a continuation clock.</param>
    /// <param name="streamId">The native A0–AF private identity.</param>
    /// <returns>The complete bounded engine-prefix private PES packet.</returns>
    internal static byte[] EnginePrivate(ReadOnlySpan<byte> ads, long? timestamp, byte streamId = 0xA0)
    {
        var payload = new byte[4 + ads.Length];
        payload[0] = 0xFF;
        payload[1] = streamId;
        ads.CopyTo(payload.AsSpan(4));
        return Pes(0xBD, payload, timestamp);
    }

    /// <summary>Splits independent ADS bytes across engine-prefix packets without deriving timestamps from byte positions.</summary>
    /// <param name="ads">The complete independently authored ADS header and body.</param>
    /// <param name="maximumPayload">The bounded ADS fragment extent, excluding the private/PES prefixes.</param>
    /// <returns>The complete selected stream, with a first-packet PTS and untimestamped continuations.</returns>
    internal static byte[] PacketizeEngineAds(ReadOnlySpan<byte> ads, int maximumPayload = 65000)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumPayload);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumPayload, 65000);
        using var output = new MemoryStream();
        var first = true;
        while (!ads.IsEmpty)
        {
            var count = Math.Min(maximumPayload, ads.Length);
            output.Write(EnginePrivate(ads[..count], first ? 3938L : null));
            first = false;
            ads = ads[count..];
        }
        return output.ToArray();
    }

    /// <summary>Concatenates caller-authored packets without adding padding or changing their boundaries.</summary>
    /// <param name="packets">The complete small packet fixtures in source order.</param>
    /// <returns>The independent complete packet listing.</returns>
    internal static byte[] Join(params byte[][] packets)
    {
        using var stream = new MemoryStream();
        foreach (var packet in packets)
        {
            stream.Write(packet);
        }
        return stream.ToArray();
    }

    /// <summary>Writes a literal MPEG timestamp field with all marker bits present.</summary>
    /// <param name="field">Exactly five caller-owned destination bytes.</param>
    /// <param name="timestamp">The nonnegative original value below 2^33.</param>
    /// <param name="prefix">The literal four-bit field prefix.</param>
    private static void WriteTimestamp(Span<byte> field, long timestamp, int prefix)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timestamp);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(timestamp, (1L << 33) - 1);
        field[0] = (byte)(prefix << 4 | (int)(timestamp >> 29 & 0x0E) | 1);
        field[1] = (byte)(timestamp >> 22);
        field[2] = (byte)(timestamp >> 14 & 0xFE | 1);
        field[3] = (byte)(timestamp >> 7);
        field[4] = (byte)(timestamp << 1 & 0xFE | 1);
    }
}
