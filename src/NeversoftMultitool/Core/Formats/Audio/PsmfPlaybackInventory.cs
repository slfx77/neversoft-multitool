// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Compares bounded revision-0012 stream declarations with identities observed by the existing complete packet walk.</summary>
/// <remarks>Only identities and fixed-size headers are retained. Padding and private-stream-2 packets remain control
/// data for this PSMF profile; unfamiliar declarations, program maps and MPEG audio never establish audio absence.</remarks>
internal sealed class PsmfPlaybackInventory
{
    private const int DirectoryCountOffset = 0x80;
    private const int DirectoryOffset = 0x82;
    private const int DirectoryEntrySize = 16;
    private readonly HashSet<byte> _declaredVideo = [];
    private readonly HashSet<byte> _declaredPrivate = [];
    private readonly HashSet<byte> _observedVideo = [];
    private readonly HashSet<byte> _observedPrivate = [];
    private readonly HashSet<byte> _nonemptyVideo = [];
    private byte _declaredAudioChannels;
    private byte _declaredAudioFrequency;
    private bool _hasDirectory;
    private bool _walkComplete;
    private string? _unsupported;
    private string? _malformed;

    /// <summary>Reads only the supported revision and bounded stream-directory rows before the existing packet walk.</summary>
    /// <param name="stream">The borrowed seekable original input, whose packet start will be restored by the caller.</param>
    /// <param name="streamStart">The validated first packet offset bounding every directory read.</param>
    /// <param name="cancellationToken">Cancels between fixed-size header and directory reads.</param>
    /// <exception cref="IOException">Original header or directory access fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller cancels inspection.</exception>
    internal void ReadDirectory(Stream stream, long streamStart, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Span<byte> version = stackalloc byte[4];
        stream.Position = 4;
        stream.ReadExactly(version);
        if (!version.SequenceEqual("0012"u8))
        {
            MarkUnsupported("The PSMF revision does not have a qualified playback directory layout.");
            return;
        }
        if (streamStart < DirectoryOffset)
        {
            MarkUnsupported("The PSMF header does not contain a complete playback stream directory.");
            return;
        }
        Span<byte> countBytes = stackalloc byte[2];
        stream.Position = DirectoryCountOffset;
        stream.ReadExactly(countBytes);
        var count = BinaryPrimitives.ReadUInt16BigEndian(countBytes);
        if (count == 0 || count > (streamStart - DirectoryOffset) / DirectoryEntrySize)
        {
            MarkUnsupported("The PSMF playback stream directory is empty or exceeds its header extent.");
            return;
        }

        Span<byte> entry = stackalloc byte[DirectoryEntrySize];
        for (var index = 0; index < count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stream.ReadExactly(entry);
            ObserveDeclaration(entry);
        }
        _hasDirectory = true;
    }

    /// <summary>Observes a non-private packet while reading at most its fixed optional PES header and one payload byte.</summary>
    /// <param name="streamId">The original top-level packet identity.</param>
    /// <param name="stream">The borrowed cursor positioned immediately after the packet-length field.</param>
    /// <param name="packetLength">The validated bounded packet extent.</param>
    /// <param name="cancellationToken">Cancels bounded header and payload access.</param>
    /// <exception cref="IOException">Original packet access fails.</exception>
    /// <exception cref="OperationCanceledException">The caller cancels inspection.</exception>
    internal void ObservePacket(byte streamId, Stream stream, int packetLength, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (streamId is >= 0xC0 and <= 0xDF || streamId == 0xBC)
        {
            MarkUnsupported("The PSMF contains MPEG audio or an unsupported program-stream map.");
            return;
        }
        if (streamId is < 0xE0 or > 0xEF)
        {
            return;
        }
        _observedVideo.Add(streamId);
        if (packetLength < 3)
        {
            MarkMalformed("The PSMF video PES header is truncated.");
            return;
        }
        Span<byte> header = stackalloc byte[3];
        stream.ReadExactly(header);
        if ((header[0] & 0xC0) != 0x80)
        {
            MarkUnsupported("The PSMF video packet has an unsupported PES header syntax.");
            return;
        }
        var optionalLength = header[2];
        if (3 + optionalLength > packetLength)
        {
            MarkMalformed("The PSMF video PES optional header exceeds its packet.");
            return;
        }
        Span<byte> optional = stackalloc byte[byte.MaxValue];
        stream.ReadExactly(optional[..optionalLength]);
        if (!HasValidTimestamps(header[1], optional[..optionalLength]))
        {
            MarkMalformed("The PSMF video PES timestamp fields are malformed.");
            return;
        }
        if (3 + optionalLength == packetLength)
        {
            return;
        }
        cancellationToken.ThrowIfCancellationRequested();
        Span<byte> payload = stackalloc byte[1];
        stream.ReadExactly(payload);
        _nonemptyVideo.Add(streamId);
    }

    /// <summary>Records each original private channel without interpreting its private-header bytes as a codec or timestamp map.</summary>
    /// <param name="channel">The private identity established by the existing bounded payload reader.</param>
    /// <param name="packet">The original PES bytes whose complete optional and private header extents were validated.</param>
    internal void ObservePrivate(byte channel, ReadOnlySpan<byte> packet)
    {
        _observedPrivate.Add(channel);
        if (!HasValidTimestamps(packet[1], packet.Slice(3, packet[2])))
        {
            MarkMalformed("The PSMF private PES timestamp fields are malformed.");
        }
        if (channel > 0x0F)
        {
            MarkUnsupported("The PSMF contains an unsupported private audio channel kind.");
        }
    }

    /// <summary>Records a full packet listing before the existing selected-track and complete-frame checks.</summary>
    internal void MarkWalkComplete() => _walkComplete = true;

    /// <summary>Retains the first unsupported-layout diagnostic independently of any malformed-source finding.</summary>
    /// <param name="diagnostic">The actual unsupported syntax, revision, codec or inventory condition.</param>
    internal void MarkUnsupported(string diagnostic) => _unsupported ??= diagnostic;

    /// <summary>Retains the first structural or selected-frame failure without classifying diagnostic strings.</summary>
    /// <param name="diagnostic">The existing container or selected-frame validation diagnostic.</param>
    internal void MarkMalformed(string diagnostic) => _malformed ??= diagnostic;

    /// <summary>Publishes an immutable candidate only after declarations, actual identities and validated audio all agree.</summary>
    /// <param name="audio">The existing selected metadata after successful validation, otherwise null.</param>
    /// <returns>A completed eligibility, unsupported-layout or malformed-source inspection.</returns>
    internal PsmfPlaybackInspection Complete(PsmfAudioProbeResult? audio)
    {
        if (_malformed is not null)
        {
            return new PsmfPlaybackInspection(PsmfPlaybackState.Malformed, _malformed, null, null, null);
        }
        if (!_hasDirectory || !_walkComplete || _declaredVideo.Count != 1 || _declaredPrivate.Count > 1 ||
            !_declaredVideo.SetEquals(_observedVideo) || !_declaredPrivate.SetEquals(_observedPrivate) ||
            !_declaredVideo.SetEquals(_nonemptyVideo))
        {
            MarkUnsupported("The PSMF declared and observed tracks do not establish one complete unambiguous playback layout.");
        }
        if (_observedPrivate.Count != 0 &&
            (audio is not { HasAudio: true } || !_observedPrivate.Contains(audio.PrivateStreamId)))
        {
            MarkUnsupported("The PSMF private audio does not have a complete supported ATRAC frame stream.");
        }
        if (audio is { HasAudio: true } &&
            (audio.Channels != _declaredAudioChannels || _declaredAudioFrequency != 2 || audio.SampleRate != 44100))
        {
            // Frequency code 2 with 44.1 kHz is the qualified original profile; other codes have no inferred mapping.
            MarkUnsupported("The PSMF declared audio layout does not match the qualified original ATRAC layout.");
        }
        if (_unsupported is not null)
        {
            return new PsmfPlaybackInspection(PsmfPlaybackState.Unsupported, _unsupported, null, null, null);
        }
        var videoId = _declaredVideo.Single();
        if (_declaredPrivate.Count == 0)
        {
            return new PsmfPlaybackInspection(PsmfPlaybackState.Eligible, null, videoId, null, null);
        }
        return new PsmfPlaybackInspection(PsmfPlaybackState.Eligible, null, videoId,
            _declaredPrivate.Single(), audio);
    }

    /// <summary>Records one complete directory row while retaining duplicate and unfamiliar declarations as unsupported.</summary>
    /// <param name="entry">The borrowed literal sixteen-byte stream declaration.</param>
    private void ObserveDeclaration(ReadOnlySpan<byte> entry)
    {
        var streamId = entry[0];
        if (streamId is >= 0xE0 and <= 0xEF)
        {
            if (!_declaredVideo.Add(streamId) || entry[1] != 0)
            {
                MarkUnsupported("The PSMF directory has an ambiguous video declaration.");
            }
        }
        else if (streamId == 0xBD)
        {
            var channel = entry[1];
            if (!_declaredPrivate.Add(channel) || channel > 0x0F)
            {
                MarkUnsupported("The PSMF directory has an ambiguous or unsupported private audio declaration.");
            }
            if (_declaredPrivate.Count == 1)
            {
                _declaredAudioChannels = entry[14];
                _declaredAudioFrequency = entry[15];
            }
        }
        else
        {
            MarkUnsupported("The PSMF directory declares an unsupported stream kind.");
        }
    }

    /// <summary>Validates declared MPEG-2 timestamp fields without assigning their values to decoded samples.</summary>
    /// <param name="flags">The original optional-header flag byte.</param>
    /// <param name="optional">The complete bounded optional-header bytes.</param>
    /// <returns>Whether timestamp absence or every declared PTS/DTS field is structurally valid.</returns>
    private static bool HasValidTimestamps(byte flags, ReadOnlySpan<byte> optional)
    {
        var timestampFlags = flags >> 6;
        if (timestampFlags == 0)
        {
            return true;
        }
        if (timestampFlags == 1 || optional.Length < 5 ||
            !MpegPesTimestamp.TryReadField(optional[..5], timestampFlags == 3 ? 3 : 2, out _))
        {
            return false;
        }
        return timestampFlags != 3 || optional.Length >= 10 &&
            MpegPesTimestamp.TryReadField(optional.Slice(5, 5), 1, out _);
    }
}
