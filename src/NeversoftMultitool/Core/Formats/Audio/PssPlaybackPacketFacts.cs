// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Collects bounded packet identities and structurally validated MPEG-2 PES timestamp candidates during the existing ADS demux walk.</summary>
internal sealed class PssPlaybackPacketFacts
{
    private int _selectedPacketCount;
    private int _firstAdsPacketBodyBytes;
    private long? _firstAdsPacketTimestamp;
    private bool _allSelectedPacketsHaveEnginePrefix = true;
    private bool _lastSelectedPacketHasEnginePrefix;
    private bool _headerStartsAfterEnginePrefix;

    /// <summary>Gets whether the packet walker completed a recognized MPEG packet.</summary>
    internal bool HasPackets { get; private set; }

    /// <summary>Gets whether an incomplete declared packet or pack header ended the walk.</summary>
    internal bool IsTruncated { get; private set; }

    /// <summary>Gets whether a recognized MPEG-2 PES header has an invalid extent or timestamp field.</summary>
    internal bool HasMalformedPesHeader { get; private set; }

    /// <summary>Gets whether a zero-length packet needs boundaries that the existing length-delimited walker cannot qualify.</summary>
    internal bool HasUnboundedPacket { get; private set; }

    /// <summary>Gets the first selected native private identity, matching the existing demux selection rule.</summary>
    internal byte? SelectedPrivateStreamId { get; private set; }

    /// <summary>Gets the first video identity whose packet supplied the retained video-clock fact.</summary>
    internal byte? FirstVideoStreamId { get; private set; }

    /// <summary>Gets the first video packet's validated PTS, or null when its syntax or payload does not qualify.</summary>
    internal long? FirstVideoPresentationTimestamp90Khz { get; private set; }

    /// <summary>Gets whether some audio-like packet requires interpretation outside the selected ADS stream.</summary>
    internal bool HasOtherAudioLikePackets { get; private set; }

    /// <summary>Gets whether another native private identity occurs alongside the selected stream.</summary>
    internal bool HasAdditionalPrivateAudioStreams { get; private set; }

    /// <summary>Gets whether the complete packet walk contains another native video stream identity.</summary>
    internal bool HasAdditionalVideoStreams { get; private set; }

    /// <summary>Gets whether the complete selected stream has the source-engine prefix and immediate first-header boundary.</summary>
    internal bool HasEnginePrivatePrefix => _selectedPacketCount > 0 && _allSelectedPacketsHaveEnginePrefix &&
        _headerStartsAfterEnginePrefix && !IsTruncated && !HasMalformedPesHeader && !HasUnboundedPacket;

    /// <summary>Records recognized packet identities without retaining encoded packet data.</summary>
    /// <param name="streamId">The MPEG stream identifier preceding the supplied bounded packet.</param>
    /// <param name="packet">The borrowed bytes after the two-byte packet-length field.</param>
    internal void ObservePacket(byte streamId, ReadOnlySpan<byte> packet)
    {
        HasPackets = true;
        if (streamId is >= 0xC0 and <= 0xDF || streamId is 0xBC or 0xBF)
        {
            HasOtherAudioLikePackets = true;
        }
        if (packet.IsEmpty)
        {
            HasUnboundedPacket = true;
        }
        if (streamId is >= 0xE0 and <= 0xEF)
        {
            var hasTimestamp = TryReadTimestamp(packet, out var timestamp, out var payloadOffset);
            if (FirstVideoStreamId is null)
            {
                FirstVideoStreamId = streamId;
                if (hasTimestamp && payloadOffset < packet.Length)
                {
                    FirstVideoPresentationTimestamp90Khz = timestamp;
                }
            }
            else if (FirstVideoStreamId.Value != streamId)
            {
                HasAdditionalVideoStreams = true;
            }
        }
        else if (streamId == 0xBD)
        {
            _ = TryReadTimestamp(packet, out _, out _);
        }
    }

    /// <summary>Marks an incomplete declared packet without changing compatibility demux behavior.</summary>
    internal void MarkTruncated() => IsTruncated = true;

    /// <summary>Records a private packet whose payload does not have the existing A0–AF ADS prefix.</summary>
    internal void ObserveUnrecognizedPrivatePacket() => HasOtherAudioLikePackets = true;

    /// <summary>Tracks first-stream selection and additional native private identities.</summary>
    /// <param name="streamId">The A0–AF identity found by the existing private-payload scanner.</param>
    /// <param name="packet">The original bounded PES packet.</param>
    /// <param name="payload">The selected borrowed payload after the existing three-byte native prefix.</param>
    internal void ObservePrivateAudio(byte streamId, ReadOnlySpan<byte> packet, ReadOnlySpan<byte> payload)
    {
        SelectedPrivateStreamId ??= streamId;
        if (streamId == SelectedPrivateStreamId.Value)
        {
            _selectedPacketCount++;
            _lastSelectedPacketHasEnginePrefix = HasEnginePrefix(streamId, packet, payload);
            _allSelectedPacketsHaveEnginePrefix &= _lastSelectedPacketHasEnginePrefix;
        }
        else
        {
            HasAdditionalPrivateAudioStreams = true;
        }
    }

    /// <summary>Retains a candidate header-bearing ADS packet PTS only for a complete first-packet header at the exact PES payload start.</summary>
    /// <param name="packet">The original borrowed PES packet, including its optional header.</param>
    /// <param name="payload">The borrowed selected ADS payload after the three-byte private prefix.</param>
    /// <param name="adsOffset">The SShd signature offset found by the unchanged demux rule.</param>
    internal void ObserveAdsHeader(ReadOnlySpan<byte> packet, ReadOnlySpan<byte> payload, int adsOffset)
    {
        if (_selectedPacketCount == 1 && adsOffset == 0 && _lastSelectedPacketHasEnginePrefix)
        {
            _headerStartsAfterEnginePrefix = true;
        }
        if (_selectedPacketCount != 1 || adsOffset != 0 || payload.Length < 0x28)
        {
            return;
        }
        if (!TryReadTimestamp(packet, out var timestamp, out var pesPayloadOffset))
        {
            return;
        }
        var nativePrefixOffset = packet.Length - payload.Length - 3;
        if (pesPayloadOffset != nativePrefixOffset && !_lastSelectedPacketHasEnginePrefix)
        {
            return;
        }
        _firstAdsPacketTimestamp = timestamp;
        _firstAdsPacketBodyBytes = payload.Length - 0x28;
    }

    /// <summary>Matches the source-engine four-byte prefix at the declared MPEG-2 PES payload boundary.</summary>
    /// <param name="streamId">The selected native A0–AF identity.</param>
    /// <param name="packet">The complete borrowed packet after its length field.</param>
    /// <param name="payload">The existing payload after native ID and two zero bytes.</param>
    /// <returns>Whether the exact prefix is FF/native-ID/00/00, with no unclassified intervening bytes.</returns>
    private bool HasEnginePrefix(byte streamId, ReadOnlySpan<byte> packet, ReadOnlySpan<byte> payload)
    {
        if (packet.Length < 3 || (packet[0] & 0xC0) != 0x80)
        {
            return false;
        }
        _ = TryReadTimestamp(packet, out _, out var payloadOffset);
        if (HasMalformedPesHeader || payloadOffset + 4 > packet.Length ||
            payloadOffset + 1 != packet.Length - payload.Length - 3)
        {
            return false;
        }
        return packet[payloadOffset] == 0xFF && packet[payloadOffset + 1] == streamId &&
               packet[payloadOffset + 2] == 0 && packet[payloadOffset + 3] == 0;
    }

    /// <summary>Admits the selected header-bearing packet PTS as a candidate only when initial complete sample data fits for every channel.</summary>
    /// <param name="codec">The already validated original ADS codec.</param>
    /// <param name="channels">The already validated original channel count.</param>
    /// <param name="interleave">The already validated physical channel-block extent.</param>
    /// <returns>The original 90 kHz packet value, or null when fragmentation, codec support, or packet extent prevents admission.</returns>
    /// <remarks>Physical byte placement does not prove that the packet PTS denotes decoded sample zero or a continuous ADS timeline.</remarks>
    internal long? GetAdsPresentationTimestamp(uint codec, int channels, int interleave)
    {
        if (_firstAdsPacketTimestamp is null)
        {
            return null;
        }
        long requiredBytes;
        switch (codec)
        {
            case 0x01:
            case 0x80000001:
                requiredBytes = channels == 1 ? sizeof(short) : (long)(channels - 1) * interleave + sizeof(short);
                break;
            case 0x10:
            case 0x02:
                requiredBytes = channels == 1 ? SpuAdpcm.BlockSize
                    : (long)(SpuAdpcm.BlockSize - 1) / interleave * channels * interleave
                      + (long)(channels - 1) * interleave + (SpuAdpcm.BlockSize - 1) % interleave + 1;
                break;
            default:
                return null;
        }
        return _firstAdsPacketBodyBytes >= requiredBytes ? _firstAdsPacketTimestamp : null;
    }

    /// <summary>Reads only validated MPEG-2 PES PTS fields, leaving raw, MPEG-1, and missing timestamps explicitly unknown.</summary>
    /// <param name="packet">The borrowed bounded packet beginning at its PES flags.</param>
    /// <param name="timestamp">The original unsigned 33-bit, 90 kHz PTS on success.</param>
    /// <param name="payloadOffset">The exact end of the declared PES optional header on success.</param>
    /// <returns>Whether a structurally valid PTS is present; malformed MPEG-2 headers also set the inspection flag.</returns>
    private bool TryReadTimestamp(ReadOnlySpan<byte> packet, out long timestamp, out int payloadOffset)
    {
        timestamp = 0;
        payloadOffset = 0;
        if (packet.IsEmpty || (packet[0] & 0xC0) != 0x80)
        {
            return false;
        }
        if (packet.Length < 3 || 3 + packet[2] > packet.Length)
        {
            HasMalformedPesHeader = true;
            return false;
        }
        payloadOffset = 3 + packet[2];
        var flags = packet[1] >> 6;
        if (flags == 0)
        {
            return false;
        }
        var required = flags == 3 ? 10 : 5;
        if (flags == 1 || packet[2] < required ||
            !TryReadTimestampField(packet.Slice(3, 5), flags == 3 ? 3 : 2, out timestamp) ||
            flags == 3 && !TryReadTimestampField(packet.Slice(8, 5), 1, out _))
        {
            HasMalformedPesHeader = true;
            return false;
        }
        return true;
    }

    /// <summary>Validates one literal five-byte PES timestamp field before combining its 33 payload bits.</summary>
    /// <param name="field">Exactly five borrowed bytes from a validated PES header extent.</param>
    /// <param name="prefix">The required PTS-only, PTS-with-DTS, or DTS field prefix.</param>
    /// <param name="timestamp">The original unsigned 33-bit field value on success.</param>
    /// <returns>Whether the prefix and all three marker bits are valid.</returns>
    private static bool TryReadTimestampField(ReadOnlySpan<byte> field, int prefix, out long timestamp)
    {
        timestamp = 0;
        if (field[0] >> 4 != prefix || (field[0] & 1) == 0 || (field[2] & 1) == 0 || (field[4] & 1) == 0)
        {
            return false;
        }
        timestamp = ((long)(field[0] >> 1) & 7) << 30 | (long)field[1] << 22 |
                    (long)(field[2] >> 1) << 15 | (long)field[3] << 7 | (uint)(field[4] >> 1);
        return true;
    }
}
