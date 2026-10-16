// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Security.Cryptography;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Maps complete decoded audio frames onto validated original PSMF AU timestamps.</summary>
/// <remarks>The original cursor is borrowed. Only bounded timestamp anchors are retained; no encoded payload,
/// decoded samples, trim, mute, header-window interpretation or integer 4,180-tick cadence is introduced.</remarks>
internal sealed class PsmfAudioClock
{
    private const long TimestampModulus = 1L << 33;
    private const int MaximumAnchors = 1_048_576;
    private const int SamplesPerAccessUnit = 2048;
    private readonly List<PsmfAudioClockAnchor> _anchors;
    private readonly long _epochOffset;
    private long _observedUnits;
    private bool _unsupported;

    /// <summary>Starts a provisional clock which cannot escape before the complete source walk succeeds.</summary>
    /// <param name="metadata">The previously validated selected soundtrack metadata.</param>
    private PsmfAudioClock(PsmfAudioProbeResult metadata)
    {
        Metadata = metadata;
        TotalFrames = (long)metadata.FrameCount * SamplesPerAccessUnit;
        _anchors = [];
    }

    /// <summary>Shares an admitted immutable anchor listing while changing only its whole-wrap epoch.</summary>
    /// <param name="original">The complete validated clock whose anchor list can no longer change.</param>
    /// <param name="epochOffset">The signed integer multiple of the 33-bit source-clock period.</param>
    private PsmfAudioClock(PsmfAudioClock original, long epochOffset)
    {
        Metadata = original.Metadata;
        TotalFrames = original.TotalFrames;
        _anchors = original._anchors;
        _epochOffset = epochOffset;
    }

    /// <summary>The exact selected metadata confirmed by the complete original timing walk.</summary>
    internal PsmfAudioProbeResult Metadata { get; }

    /// <summary>The full decoded-capacity frame extent, including original lead-in.</summary>
    internal long TotalFrames { get; }

    /// <summary>The canonical SHA256 of the clock recipe, original metadata and actual unwrapped anchors.</summary>
    internal string Identity { get; private set; } = string.Empty;

    /// <summary>Builds a bounded source clock through the existing strict packet and complete-AU reader.</summary>
    /// <param name="original">The borrowed readable, seekable PSMF cursor, consumed but left open.</param>
    /// <param name="metadata">The exact selected soundtrack metadata to verify against this complete pass.</param>
    /// <param name="cancellationToken">Cancels source reads, callbacks and identity generation.</param>
    /// <returns>The original clock, or null for absent anchors, ambiguous/backward time or the anchor limit.</returns>
    /// <exception cref="InvalidDataException">Framing, a selected pointer/timestamp or metadata equivalence fails.</exception>
    /// <exception cref="IOException">The borrowed source fails.</exception>
    /// <exception cref="OperationCanceledException">The original caller cancels the walk.</exception>
    internal static PsmfAudioClock? TryRead(Stream original, PsmfAudioProbeResult metadata,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(metadata);
        cancellationToken.ThrowIfCancellationRequested();
        if (metadata.HasAudio && (metadata.FrameCount <= 0 || metadata.FrameSize <= 0 || metadata.SampleRate <= 0))
        {
            throw new InvalidDataException("The selected PSMF audio metadata has no valid frame layout.");
        }
        var clock = new PsmfAudioClock(metadata);
        var observed = PsmfAudioExtractor.ReadTiming(original, clock.ObservePacket, clock.ObserveAccessUnit,
            cancellationToken);
        if (observed != metadata || clock._observedUnits != metadata.FrameCount)
        {
            throw new InvalidDataException("PSMF audio metadata changed before source-clock validation.");
        }
        if (clock._unsupported || clock._anchors.Count == 0)
        {
            return null;
        }
        clock.Identity = clock.CreateIdentity(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return clock;
    }

    /// <summary>Aligns only the complete clock's wrap epoch to an independently decoded source timestamp.</summary>
    /// <param name="reference">The selected original video's actual common-clock origin, possibly negative.</param>
    /// <param name="cancellationToken">Cancels epoch-sensitive identity generation without changing this clock.</param>
    /// <returns>A clock in the nearest whole-wrap epoch, this clock for zero shift, or null for an exact half-period tie.</returns>
    /// <remarks>This preserves every original within-epoch offset, quantized anchor and positive gap. It does not
    /// co-start tracks or move audio to the reference timestamp. Admitted anchors are shared without mutation.</remarks>
    internal PsmfAudioClock? AlignEpoch(TimeSpan reference, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var anchor = _anchors[0];
        var origin = ((Int128)anchor.Timestamp90Khz + _epochOffset) * Metadata.SampleRate -
                     (Int128)anchor.Frame * 90_000;
        var difference = (Int128)reference.Ticks * 90_000 * Metadata.SampleRate -
                         origin * TimeSpan.TicksPerSecond;
        var period = (Int128)TimestampModulus * Metadata.SampleRate * TimeSpan.TicksPerSecond;
        var epochs = difference / period;
        var remainder = difference % period;
        var doubledRemainder = Int128.Abs(remainder) * 2;
        if (doubledRemainder == period)
        {
            return null;
        }
        if (doubledRemainder > period)
        {
            epochs += Int128.Sign(remainder);
        }
        if (epochs == 0)
        {
            return this;
        }
        var aligned = new PsmfAudioClock(this, checked((long)(_epochOffset + epochs * TimestampModulus)));
        aligned.Identity = aligned.CreateIdentity(cancellationToken);
        return aligned;
    }

    /// <summary>Returns a frame's source time using its preceding actual anchor and rational sample progression.</summary>
    /// <param name="frame">A complete frame index from zero through the inclusive end position.</param>
    /// <returns>Source time rounded down to a TimeSpan tick; a late first anchor also defines preceding frames.</returns>
    internal TimeSpan Timestamp(long frame)
    {
        ValidateFrame(frame);
        return TimeSpan.FromTicks(Ticks(_anchors[AnchorAt(frame)], frame));
    }

    /// <summary>Finds the earliest complete frame at or after a requested source time.</summary>
    /// <param name="position">The original source-clock request, including requests inside positive gaps.</param>
    /// <returns>The smallest qualifying frame, clamped to zero through the inclusive end position.</returns>
    internal long FrameAtOrAfter(TimeSpan position)
    {
        long low = 0;
        var high = TotalFrames;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (Timestamp(middle) < position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }
        return low;
    }

    /// <summary>Bounds a PCM read so it cannot cross an actual source timestamp anchor.</summary>
    /// <param name="frame">The next complete frame index, including the inclusive end position.</param>
    /// <param name="maximumFrames">The caller's nonnegative complete-frame buffer capacity.</param>
    /// <returns>The available frame count before the next anchor or EOF, or zero at EOF.</returns>
    internal int FramesToNextAnchor(long frame, int maximumFrames)
    {
        ValidateFrame(frame);
        ArgumentOutOfRangeException.ThrowIfNegative(maximumFrames);
        var next = AnchorAt(frame) + 1;
        var boundary = next < _anchors.Count ? _anchors[next].Frame : TotalFrames;
        if (frame < _anchors[0].Frame)
        {
            boundary = _anchors[0].Frame;
        }
        return (int)Math.Min(maximumFrames, boundary - frame);
    }

    /// <summary>Validates selected pointers before retaining only actual timestamped AU starts.</summary>
    /// <param name="packet">The existing reader's fixed-size original packet observation.</param>
    private void ObservePacket(PsmfAudioPacketTiming packet)
    {
        if (!Metadata.HasAudio || packet.PrivateStreamId != Metadata.PrivateStreamId)
        {
            return;
        }
        if (packet.HasMalformedTimestamp)
        {
            throw new InvalidDataException("The selected PSMF audio packet has malformed timestamps.");
        }
        var pointer = (int)(packet.PrivateHeader & ushort.MaxValue);
        if (pointer == ushort.MaxValue)
        {
            if (packet.PresentationTimestamp90Khz is not null)
            {
                throw new InvalidDataException("A PSMF continuation packet assigns PTS without an AU start.");
            }
            return;
        }
        var target = packet.ElementaryOffset + pointer;
        if (pointer >= packet.PayloadLength || target % Metadata.FrameSize != 0)
        {
            throw new InvalidDataException("The PSMF private pointer does not select an original AU header.");
        }
        if (packet.PresentationTimestamp90Khz is { } timestamp)
        {
            AddAnchor(target / Metadata.FrameSize * SamplesPerAccessUnit, timestamp);
        }
    }

    /// <summary>Confirms complete original frame boundaries without retaining their payload or event history.</summary>
    /// <param name="unit">The real reader's completed selected access unit.</param>
    private void ObserveAccessUnit(PsmfAudioAccessUnit unit)
    {
        if (!Metadata.HasAudio || unit.PrivateStreamId != Metadata.PrivateStreamId)
        {
            return;
        }
        if (unit.FrameSize != Metadata.FrameSize || unit.FrameOrdinal != _observedUnits ||
            unit.ElementaryOffset != _observedUnits * Metadata.FrameSize)
        {
            throw new InvalidDataException("The selected PSMF AU boundaries contradict their audio metadata.");
        }
        _observedUnits++;
    }

    /// <summary>Unwraps unambiguous forward PTS and preserves every admitted timestamp boundary.</summary>
    /// <param name="frame">The pointer-selected complete PCM frame position.</param>
    /// <param name="timestamp">The original unsigned 33-bit PTS.</param>
    private void AddAnchor(long frame, long timestamp)
    {
        if (_anchors.Count == MaximumAnchors)
        {
            _unsupported = true;
            return;
        }
        if (_anchors.Count > 0)
        {
            var previous = _anchors[^1];
            var advance = (timestamp - previous.Timestamp90Khz) & (TimestampModulus - 1);
            if (advance >= TimestampModulus / 2)
            {
                _unsupported = true;
            }
            timestamp = previous.Timestamp90Khz + advance;
            if (Ticks(previous, frame - 1) >= Ticks(new PsmfAudioClockAnchor(frame, timestamp), frame))
            {
                _unsupported = true;
            }
        }
        _anchors.Add(new PsmfAudioClockAnchor(frame, timestamp));
    }

    /// <summary>Locates the preceding anchor, using the first actual observation for any earlier frame.</summary>
    /// <param name="frame">A validated complete frame position.</param>
    /// <returns>An index into the immutable admitted anchor listing.</returns>
    private int AnchorAt(long frame)
    {
        var low = 0;
        var high = _anchors.Count - 1;
        while (low < high)
        {
            var middle = low + (high - low + 1) / 2;
            if (_anchors[middle].Frame <= frame)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }
        return low;
    }

    /// <summary>Converts one exact source-clock/sample-rate fraction without intermediate rounding or overflow.</summary>
    /// <param name="anchor">The actual original timestamp defining this segment.</param>
    /// <param name="frame">The complete PCM frame position, possibly preceding the first anchor.</param>
    /// <returns>The mathematical floor of the rational TimeSpan tick position.</returns>
    private long Ticks(PsmfAudioClockAnchor anchor, long frame)
    {
        var numerator = (((Int128)anchor.Timestamp90Khz + _epochOffset) * Metadata.SampleRate +
                         ((Int128)frame - anchor.Frame) * 90_000) * TimeSpan.TicksPerSecond;
        var denominator = (Int128)90_000 * Metadata.SampleRate;
        var quotient = numerator / denominator;
        if (numerator < 0 && numerator % denominator != 0)
        {
            quotient--;
        }
        return checked((long)quotient);
    }

    /// <summary>Checks both ordinary sample positions and the shared decoder's inclusive EOF seek position.</summary>
    /// <param name="frame">The requested complete PCM frame index.</param>
    private void ValidateFrame(long frame)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(frame, TotalFrames);
    }

    /// <summary>Hashes versioned little-endian metadata and actual anchors without building a second retained listing.</summary>
    /// <param name="cancellationToken">Cancels bounded per-anchor hash updates.</param>
    /// <returns>The stable uppercase SHA256 recipe identity, independent of input paths.</returns>
    private string CreateIdentity(CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData("nmt-psmf-audio-clock-v1\0"u8);
        Span<byte> metadata = stackalloc byte[48];
        metadata.Clear();
        metadata[0] = Metadata.HasAudio ? (byte)1 : (byte)0;
        metadata[1] = Metadata.PrivateStreamId;
        BinaryPrimitives.WriteInt32LittleEndian(metadata[4..], Metadata.PacketCount);
        BinaryPrimitives.WriteInt32LittleEndian(metadata[8..], Metadata.FrameCount);
        BinaryPrimitives.WriteInt32LittleEndian(metadata[12..], Metadata.FrameSize);
        BinaryPrimitives.WriteInt32LittleEndian(metadata[16..], Metadata.SampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(metadata[20..], Metadata.Channels);
        BinaryPrimitives.WriteInt64LittleEndian(metadata[24..], BitConverter.DoubleToInt64Bits(Metadata.DurationSeconds));
        BinaryPrimitives.WriteInt64LittleEndian(metadata[32..], _anchors.Count);
        BinaryPrimitives.WriteInt64LittleEndian(metadata[40..], _epochOffset);
        hash.AppendData(metadata);
        Span<byte> bytes = stackalloc byte[16];
        foreach (var anchor in _anchors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            BinaryPrimitives.WriteInt64LittleEndian(bytes, anchor.Frame);
            BinaryPrimitives.WriteInt64LittleEndian(bytes[8..], anchor.Timestamp90Khz);
            hash.AppendData(bytes);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
}
