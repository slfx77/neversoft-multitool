using System.Buffers.Binary;
using System.Text;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Nds;

/// <summary>Reads the same Nitro metadata grammar from borrowed bytes or a bounded stream with fixed-size caching.</summary>
/// <remarks>The caller owns stream lifetime and coordinate origin. Stream metadata uses one 64 KiB cache;
/// byte input is borrowed without a copy. Returned strings and directory descriptors remain result storage.</remarks>
internal ref struct NdsArchiveCursor
{
    private const int CacheSize = 64 * 1024;
    private readonly BorrowedBinaryReader _reader;
    private readonly byte[]? _cache;
    private long _cacheOffset;
    private int _cacheLength;

    /// <summary>Borrows the existing complete byte payload without allocating a metadata cache.</summary>
    /// <param name="data">The unchanged ROM bytes.</param>
    internal NdsArchiveCursor(ReadOnlySpan<byte> data)
    {
        _reader = new BorrowedBinaryReader(data);
        _cache = null;
        _cacheOffset = -1;
    }

    /// <summary>Borrows the admitted zero-based stream and allocates one fixed metadata cache.</summary>
    /// <param name="input">The admitted source cursor at zero, retained and serialized by its caller.</param>
    internal NdsArchiveCursor(Stream input)
    {
        _reader = new BorrowedBinaryReader(input);
        _cache = new byte[CacheSize];
        _cacheOffset = -1;
    }

    /// <summary>The captured metadata extent, without inspecting the source again.</summary>
    internal readonly long Length => _reader.Length;

    /// <summary>Fills a bounded metadata destination with the shared reader's original exact-range checks.</summary>
    /// <param name="offset">The zero-based metadata offset.</param>
    /// <param name="destination">The caller's scalar or header scratch storage.</param>
    /// <exception cref="ArgumentOutOfRangeException">The requested range exceeds the original payload.</exception>
    /// <exception cref="IOException">An admitted source reread fails.</exception>
    internal void Read(long offset, scoped Span<byte> destination)
    {
        if (_cache is null || offset < 0 || offset > Length || destination.Length > Length - offset)
        {
            _reader.Read(offset, destination);
            return;
        }
        while (!destination.IsEmpty)
        {
            var blockOffset = offset / CacheSize * CacheSize;
            if (_cacheOffset != blockOffset)
            {
                var count = (int)Math.Min(CacheSize, Length - blockOffset);
                _reader.Read(blockOffset, _cache.AsSpan(0, count));
                _cacheOffset = blockOffset;
                _cacheLength = count;
            }
            var inside = (int)(offset - _cacheOffset);
            var copied = Math.Min(destination.Length, _cacheLength - inside);
            _cache.AsSpan(inside, copied).CopyTo(destination);
            destination = destination[copied..];
            offset += copied;
        }
    }

    /// <summary>Reads one original Nitro name-table byte.</summary>
    /// <param name="offset">The byte's original ROM offset.</param>
    /// <returns>The unchanged byte value.</returns>
    /// <exception cref="IndexOutOfRangeException">The original byte-indexing boundary is exceeded.</exception>
    internal byte ReadByte(long offset)
    {
        if (offset < 0 || offset >= Length)
        {
#pragma warning disable S112, CA2201 // Preserve the original ROM byte-indexing exception for malformed Nitro offsets.
            throw new IndexOutOfRangeException();
#pragma warning restore S112, CA2201
        }
        Span<byte> value = stackalloc byte[1];
        Read(offset, value);
        return value[0];
    }

    /// <summary>Reads one little-endian Nitro directory field.</summary>
    /// <param name="offset">The field's original ROM offset.</param>
    /// <returns>The unchanged unsigned value.</returns>
    internal ushort ReadUInt16(long offset)
    {
        Span<byte> value = stackalloc byte[2];
        Read(offset, value);
        return BinaryPrimitives.ReadUInt16LittleEndian(value);
    }

    /// <summary>Reads one little-endian header, FAT or overlay field.</summary>
    /// <param name="offset">The field's original ROM offset.</param>
    /// <returns>The unchanged unsigned value.</returns>
    internal uint ReadUInt32(long offset)
    {
        Span<byte> value = stackalloc byte[4];
        Read(offset, value);
        return BinaryPrimitives.ReadUInt32LittleEndian(value);
    }

    /// <summary>Decodes an original length-prefixed Nitro name with the existing ASCII replacement behavior.</summary>
    /// <param name="offset">The first encoded name byte.</param>
    /// <param name="length">The original seven-bit name length.</param>
    /// <returns>The unchanged ASCII name.</returns>
    internal string ReadName(long offset, int length)
    {
        Span<byte> name = stackalloc byte[127];
        var encoded = name[..length];
        Read(offset, encoded);
        return Encoding.ASCII.GetString(encoded);
    }
}
