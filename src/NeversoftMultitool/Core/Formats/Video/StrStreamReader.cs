using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Shares metadata scanning and bounded frame assembly between legacy STR APIs and portable poster sources.</summary>
/// <remarks>The caller owns the readable seekable stream and serializes access. After interrupted sequential work,
/// call Reset before resuming; neither this reader nor its scans dispose the source.</remarks>
internal sealed class StrStreamReader
{
    /// <summary>The largest admitted compressed frame for the poster profile.</summary>
    internal const int MaximumFrameBytes = 16 * 1024 * 1024;
    /// <summary>The largest admitted coded width or height for the poster profile.</summary>
    internal const int MaximumDimension = 2048;
    /// <summary>The largest admitted coded pixel count for the poster profile.</summary>
    internal const int MaximumPixels = 1_048_576;
    private readonly StrSectorReader _sectors;
    private readonly StrFrameCursor _cursor;
    private readonly bool _posterProfile;

    /// <summary>Recognizes layout and retains one independent sequential frame cursor without buffering the source.</summary>
    /// <param name="input">Borrowed protected seekable stream.</param>
    /// <param name="posterProfile">True requires an admitted video layout and bounds complete frame dimensions/payload; false preserves legacy raw-prefix fallback.</param>
    /// <param name="cancellationToken">Cancels header recognition.</param>
    /// <exception cref="NotSupportedException">A poster input does not match a recognized STR video layout.</exception>
    internal StrStreamReader(Stream input, bool posterProfile = true, CancellationToken cancellationToken = default)
    {
        _sectors = new StrSectorReader(input, cancellationToken);
        _posterProfile = posterProfile;
        _cursor = new StrFrameCursor(_sectors, posterProfile);
        if (posterProfile && !IsStrFile(cancellationToken))
            throw new NotSupportedException("Input is not a supported STR poster source.");
    }

    /// <summary>Checks the same aligned-layout, AFS rejection and first-sixteen-sector video recognition as the byte API.</summary>
    /// <param name="cancellationToken">Cancels sector-prefix reads.</param><returns>Whether video markers are present in the admitted probe range.</returns>
    internal bool IsStrFile(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_sectors.IsRecognizedLayout || _sectors.SectorCount == 0) return false;
        Span<byte> header = stackalloc byte[StrSectorReader.HeaderBytes];
        _sectors.Read(0, header, cancellationToken);
        if (header[..4].SequenceEqual("AFS\0"u8)) return false;
        for (long sector = 0; sector < Math.Min(_sectors.SectorCount, 16); sector++)
        {
            _sectors.Read(sector, header, cancellationToken);
            if ((header[2] & 0x04) == 0 && StrSectorReader.TryVideoDimensions(header, out _, out _)) return true;
        }
        return false;
    }

    /// <summary>Counts complete frames and reads first dimensions, audio presence and exact sector-derived rate without payload reads.</summary>
    /// <param name="cancellationToken">Cancels metadata scans.</param><returns>Metadata independent of the current sequential frame position.</returns>
    /// <remarks>The independent frame census observes every audio flag, including sectors after an incomplete final
    /// frame. Timing retains its separate first-region calculation; XA validation remains the audio cursor's responsibility.</remarks>
    internal StrStreamMetadata Scan(CancellationToken cancellationToken = default)
    {
        var cursor = new StrFrameCursor(_sectors, _posterProfile);
        long count = 0;
        var width = 0;
        var height = 0;
        while (cursor.ReadNext(cancellationToken) is { } frame)
        {
            if (count == 0) { width = frame.Width; height = frame.Height; }
            count++;
        }
        return new StrStreamMetadata(count, width, height, GetSectorsPerFrame(cancellationToken), cursor.HasAudioSeen);
    }

    /// <summary>Counts complete frames through a separate metadata cursor without materializing compressed bytes.</summary>
    /// <param name="cancellationToken">Cancels between sector headers.</param><returns>The complete frame count.</returns>
    internal long CountFrames(CancellationToken cancellationToken = default)
    {
        var cursor = new StrFrameCursor(_sectors, _posterProfile);
        long count = 0;
        while (cursor.ReadNext(cancellationToken) is not null) count++;
        return count;
    }

    /// <summary>Assembles only the next complete frame using final duplicate occurrences in ascending chunk order.</summary>
    /// <param name="cancellationToken">Cancels metadata and bounded compressed reads.</param><returns>One independently owned frame, or null at EOF.</returns>
    internal StrDemuxer.StrFrame? ReadNextFrame(CancellationToken cancellationToken = default)
    {
        var frame = _cursor.ReadNext(cancellationToken);
        if (frame is null) return null;
        var data = new byte[frame.PayloadBytes];
        var offset = 0;
        foreach (var chunk in frame.Chunks)
        {
            _sectors.ReadAt(chunk.Offset, data.AsSpan(offset, chunk.Length), cancellationToken);
            offset += chunk.Length;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return new StrDemuxer.StrFrame
        {
            FrameNumber = frame.FrameNumber, Width = frame.Width, Height = frame.Height,
            QuantizationScale = data.Length >= 6 ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4)) : 0,
            Data = data
        };
    }

    /// <summary>Advances past one complete frame without reading or allocating its compressed payload.</summary>
    /// <param name="cancellationToken">Cancels header scanning.</param><returns>Whether a complete frame was skipped.</returns>
    internal bool SkipNextFrame(CancellationToken cancellationToken = default) => _cursor.ReadNext(cancellationToken) is not null;

    /// <summary>Restarts sequential frame grouping without changing metadata or source ownership.</summary>
    internal void Reset() => _cursor.Reset();

    /// <summary>Finds audio sectors by their existing submode bit without decoding audio.</summary>
    /// <param name="cancellationToken">Cancels sector reads.</param><returns>Whether an audio sector exists.</returns>
    internal bool HasAudio(CancellationToken cancellationToken = default)
    {
        Span<byte> header = stackalloc byte[3];
        for (long sector = 0; sector < _sectors.SectorCount; sector++)
        {
            _sectors.Read(sector, header, cancellationToken);
            if ((header[2] & 0x04) != 0) return true;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return false;
    }

    /// <summary>Visits normalized audio sectors using one borrowed buffer without changing the video frame cursor.</summary>
    /// <param name="visitor">Consumes the current header or sector synchronously; it must not retain the borrowed memory.</param>
    /// <param name="headersOnly">Whether to provide only the duplicated eight-byte XA subheader.</param>
    /// <param name="channelFilter">An optional XA channel byte, or null to visit every audio sector.</param>
    /// <param name="cancellationToken">Cancels source reads and stops between visitor calls.</param>
    /// <exception cref="ArgumentNullException">The visitor is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The channel filter is not a byte value.</exception>
    internal void VisitAudioSectors(Action<ReadOnlyMemory<byte>> visitor, bool headersOnly = false,
        int? channelFilter = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(visitor);
        if (channelFilter is < 0 or > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(channelFilter));
        }

        var buffer = new byte[StrSectorReader.SectorBytes];
        for (long sector = 0; sector < _sectors.SectorCount; sector++)
        {
            _sectors.Read(sector, buffer.AsSpan(0, 8), cancellationToken);
            if ((buffer[2] & 0x04) == 0 || channelFilter is { } channel && buffer[1] != channel)
            {
                continue;
            }

            if (!headersOnly)
            {
                _sectors.Read(sector, buffer, cancellationToken);
            }

            visitor(buffer.AsMemory(0, headersOnly ? 8 : buffer.Length));
            cancellationToken.ThrowIfCancellationRequested();
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>Copies normalized audio sectors for the existing byte-array extraction API.</summary>
    /// <param name="cancellationToken">Cancels reads and copies.</param><returns>An owned complete audio-sector array.</returns>
    /// <remarks>This legacy extraction intentionally returns the whole audio payload; poster scans do not call it.</remarks>
    internal byte[] ExtractAudioSectors(CancellationToken cancellationToken = default)
    {
        using var output = new MemoryStream();
        var buffer = new byte[StrSectorReader.SectorBytes];
        for (long sector = 0; sector < _sectors.SectorCount; sector++)
        {
            _sectors.Read(sector, buffer.AsSpan(0, 3), cancellationToken);
            if ((buffer[2] & 0x04) == 0) continue;
            _sectors.Read(sector, buffer, cancellationToken);
            output.Write(buffer);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return output.ToArray();
    }

    /// <summary>Preserves the existing first-frame-region 150-sectors-per-second timing assumption.</summary>
    /// <param name="cancellationToken">Cancels header reads.</param><returns>Positive sectors per frame, or ten for the existing 15 fps fallback.</returns>
    internal long GetSectorsPerFrame(CancellationToken cancellationToken = default)
    {
        var chunks = 0;
        var firstNumber = -1;
        long audio = 0;
        Span<byte> header = stackalloc byte[StrSectorReader.HeaderBytes];
        for (long sector = 0; sector < _sectors.SectorCount; sector++)
        {
            _sectors.Read(sector, header, cancellationToken);
            if ((header[2] & 0x04) != 0)
            {
                if (firstNumber >= 0 && chunks > 0) audio++;
                continue;
            }
            if (!StrSectorReader.TryVideoDimensions(header, out _, out _)) continue;
            var number = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(header[16..]));
            if (firstNumber < 0)
            {
                firstNumber = number;
                chunks = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
            }
            else if (number != firstNumber) break;
        }
        cancellationToken.ThrowIfCancellationRequested();
        return chunks > 0 && chunks + audio > 0 ? chunks + audio : 10;
    }

    /// <summary>Gets the legacy floating-point rate from the exact sector denominator.</summary>
    /// <param name="cancellationToken">Cancels timing header reads.</param><returns>The frame rate in frames per second.</returns>
    internal double GetFrameRate(CancellationToken cancellationToken = default) => 150.0 / GetSectorsPerFrame(cancellationToken);
}
