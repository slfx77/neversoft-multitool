using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Maps supported STR layouts to bounded normalized sector reads over caller-owned input.</summary>
internal sealed class StrSectorReader
{
    internal const int SectorBytes = 2336;
    internal const int HeaderBytes = 40;
    private readonly Stream _input;
    private readonly long _length;
    private readonly int _stride;
    private readonly int _origin;

    /// <summary>Recognizes standard or RIFF/CDXA sectors without copying the source payload.</summary>
    /// <param name="input">Borrowed readable seekable stream, serialized and protected from mutation by its owner.</param>
    /// <param name="cancellationToken">Cancels layout reads.</param>
    /// <exception cref="ArgumentException">Input lacks read or seek support.</exception>
    internal StrSectorReader(Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.CanRead || !input.CanSeek)
            throw new ArgumentException("STR sector input must be readable and seekable.", nameof(input));
        cancellationToken.ThrowIfCancellationRequested();
        _input = input;
        _length = input.Length;
        _stride = SectorBytes;
        if (_length >= 44 + 2352 && (_length - 44) % 2352 == 0)
        {
            Span<byte> signature = stackalloc byte[12];
            ReadAt(0, signature, cancellationToken);
            if (signature[..4].SequenceEqual("RIFF"u8) && signature[8..].SequenceEqual("CDXA"u8))
            {
                _origin = 44 + 16;
                _stride = 2352;
                SectorCount = (_length - 44) / 2352;
                IsRecognizedLayout = true;
                return;
            }
        }
        SectorCount = _length / SectorBytes;
        IsRecognizedLayout = _length >= SectorBytes && _length % SectorBytes == 0;
    }

    /// <summary>The complete normalized sectors, including the legacy raw-prefix fallback for unaligned input.</summary>
    internal long SectorCount { get; }
    /// <summary>Whether input matches an admitted aligned standard or RIFF/CDXA layout.</summary>
    internal bool IsRecognizedLayout { get; }

    /// <summary>Reads one sector prefix or complete normalized sector into caller-owned storage.</summary>
    /// <param name="sector">Zero-based normalized sector ordinal.</param><param name="destination">At most 2336 bytes.</param>
    /// <param name="cancellationToken">Cancels short reads.</param>
    internal void Read(long sector, Span<byte> destination, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(sector);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(sector, SectorCount);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(destination.Length, SectorBytes);
        ReadAt(GetOffset(sector), destination, cancellationToken);
    }

    /// <summary>Gets the physical offset of one normalized sector after any raw sync bytes.</summary>
    /// <param name="sector">The normalized sector ordinal.</param><returns>Its source byte offset.</returns>
    internal long GetOffset(long sector) => checked(_origin + sector * _stride);

    /// <summary>Reads exactly the requested bounded range without disposing or retaining destination storage.</summary>
    /// <param name="offset">Absolute source offset.</param><param name="destination">The exact destination range.</param>
    /// <param name="cancellationToken">Cancels before and between short reads.</param>
    /// <exception cref="IOException">The source length changed or a requested range is truncated.</exception>
    internal void ReadAt(long offset, Span<byte> destination, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_input.Length != _length) throw new IOException("STR source length changed during the request.");
        if (offset < 0 || offset > _length - destination.Length)
            throw new EndOfStreamException("STR sector range is truncated.");
        _input.Position = offset;
        while (!destination.IsEmpty)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = _input.Read(destination[..Math.Min(destination.Length, SectorBytes)]);
            cancellationToken.ThrowIfCancellationRequested();
            if (read == 0) throw new EndOfStreamException("STR sector data is truncated.");
            destination = destination[read..];
        }
    }

    /// <summary>Checks the existing video header markers and positive dimensions in a normalized sector prefix.</summary>
    /// <param name="header">At least the first 40 normalized sector bytes.</param>
    /// <param name="width">Decoded positive width, or zero.</param><param name="height">Decoded positive height, or zero.</param>
    /// <returns>Whether the prefix describes a video sector.</returns>
    internal static bool TryVideoDimensions(ReadOnlySpan<byte> header, out ushort width, out ushort height)
    {
        width = height = 0;
        if (header.Length < HeaderBytes || BinaryPrimitives.ReadUInt16LittleEndian(header[8..]) != 0x0160 ||
            BinaryPrimitives.ReadUInt16LittleEndian(header[10..]) != 0x8001) return false;
        width = BinaryPrimitives.ReadUInt16LittleEndian(header[24..]);
        height = BinaryPrimitives.ReadUInt16LittleEndian(header[26..]);
        return width > 0 && height > 0;
    }
}
