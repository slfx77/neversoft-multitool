using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Walks complete STR frames using bounded chunk occurrence metadata and the legacy completion rules.</summary>
internal sealed class StrFrameCursor
{
    private readonly StrSectorReader _sectors;
    private readonly bool _posterProfile;
    private readonly SortedDictionary<int, StrFrameChunk> _chunks = new();
    private long _nextSector;
    private int _frameNumber = -1;
    private int _width;
    private int _height;
    private int _expectedChunks;
    private bool _consistent = true;
    private bool _ended;

    /// <summary>Creates an independent metadata cursor over a borrowed sector reader.</summary>
    /// <param name="sectors">The shared serialized source reader.</param><param name="posterProfile">Whether complete frames require poster admission.</param>
    internal StrFrameCursor(StrSectorReader sectors, bool posterProfile)
    {
        _sectors = sectors;
        _posterProfile = posterProfile;
    }

    /// <summary>Whether any sector visited since construction or Reset has the original audio submode bit.</summary>
    /// <remarks>This cumulative observation covers the complete source only after ReadNext reaches EOF;
    /// it does not validate XA subheaders, decode audio or retain payloads.</remarks>
    internal bool HasAudioSeen { get; private set; }

    /// <summary>Restarts frame grouping without reading input or replacing the source owner.</summary>
    internal void Reset()
    {
        _nextSector = 0;
        _frameNumber = -1;
        _width = _height = _expectedChunks = 0;
        _consistent = true;
        _ended = false;
        HasAudioSeen = false;
        _chunks.Clear();
    }

    /// <summary>Returns the next complete frame's metadata, skipping audio and malformed/incomplete groups.</summary>
    /// <param name="cancellationToken">Cancels between sector headers and before metadata publication.</param>
    /// <returns>One frame with at most 65536 distinct ushort-indexed chunks, or null at EOF.</returns>
    /// <exception cref="NotSupportedException">A complete frame exceeds the selected poster profile.</exception>
    internal StrFrameInfo? ReadNext(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_ended) return null;
        Span<byte> header = stackalloc byte[StrSectorReader.HeaderBytes];
        while (_nextSector < _sectors.SectorCount)
        {
            var sector = _nextSector;
            _sectors.Read(sector, header, cancellationToken);
            _nextSector++;
            if ((header[2] & 0x04) != 0)
            {
                HasAudioSeen = true;
                continue;
            }
            if (!StrSectorReader.TryVideoDimensions(header, out var width, out var height))
            {
                continue;
            }
            var index = BinaryPrimitives.ReadUInt16LittleEndian(header[12..]);
            var count = BinaryPrimitives.ReadUInt16LittleEndian(header[14..]);
            var number = unchecked((int)BinaryPrimitives.ReadUInt32LittleEndian(header[16..]));
            StrFrameInfo? previous = null;
            if (number != _frameNumber)
            {
                previous = Complete(cancellationToken);
                _frameNumber = number;
                _width = width;
                _height = height;
                _expectedChunks = count;
                _consistent = true;
                _chunks.Clear();
            }
            else if (count != _expectedChunks) _consistent = false;
            var length = (header[2] & 0x20) != 0 ? 2292 : 2016;
            _chunks[index] = new StrFrameChunk(_sectors.GetOffset(sector) + StrSectorReader.HeaderBytes, length);
            cancellationToken.ThrowIfCancellationRequested();
            if (previous is not null) return previous;
        }
        var final = Complete(cancellationToken);
        _ended = true;
        _chunks.Clear();
        return final;
    }

    /// <summary>Applies the existing count, signed-identity and complete-index-set rules without reading payloads.</summary>
    /// <param name="cancellationToken">Cancels metadata assembly.</param>
    /// <returns>A complete admitted metadata document, or null for an incomplete group.</returns>
    private StrFrameInfo? Complete(CancellationToken cancellationToken)
    {
        if (_frameNumber < 0 || !_consistent || _expectedChunks <= 0 || _chunks.Count != _expectedChunks)
            return null;
        var bytes = 0;
        foreach (var pair in _chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (pair.Key < 0 || pair.Key >= _expectedChunks) return null;
            bytes = checked(bytes + pair.Value.Length);
        }
        if (_posterProfile && (_width > StrStreamReader.MaximumDimension || _height > StrStreamReader.MaximumDimension ||
            (long)_width * _height > StrStreamReader.MaximumPixels || bytes > StrStreamReader.MaximumFrameBytes))
            throw new NotSupportedException("STR frame exceeds the bounded poster profile.");
        cancellationToken.ThrowIfCancellationRequested();
        return new StrFrameInfo(_frameNumber, _width, _height, _chunks.Values.ToArray(), bytes);
    }
}
