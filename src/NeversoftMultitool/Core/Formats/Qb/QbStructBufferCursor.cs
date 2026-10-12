using System.Text;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>
///     Borrows either an encoded span or one readable, seekable stream extent for
///     the serialized struct grammar. Only scalar reads use the caller's fixed scratch;
///     stream strings use bounded stack windows and allocate their decoded result only.
/// </summary>
internal ref struct QbStructBufferCursor
{
    internal const int ScalarScratchLength = 12;
    private const int StringWindowLength = 1024;
    private readonly ReadOnlySpan<byte> _data;
    private readonly Span<byte> _scratch;
    private readonly Stream? _stream;
    private readonly long _start;
    private readonly long _length;
    private long _position;
    private bool _hasPeekedByte;
    private byte _peekedByte;

    /// <summary>Creates a zero-copy cursor over the complete borrowed encoded span.</summary>
    /// <param name="data">Immutable encoded input.</param>
    /// <param name="scratch">The parser's twelve-byte stack scratch.</param>
    internal QbStructBufferCursor(ReadOnlySpan<byte> data, Span<byte> scratch)
    {
        _data = data;
        _scratch = scratch;
        _stream = null;
        _start = 0;
        _length = data.Length;
        _position = 0;
        _hasPeekedByte = false;
        _peekedByte = 0;
    }

    /// <summary>Captures the current-to-end extent without owning, staging or closing the input.</summary>
    /// <param name="stream">Exclusively borrowed readable, seekable stream.</param>
    /// <param name="scratch">The parser's twelve-byte stack scratch.</param>
    internal QbStructBufferCursor(Stream stream, Span<byte> scratch)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("The struct input must be readable and seekable.", nameof(stream));
        }

        _start = stream.Position;
        var end = stream.Length;
        if (_start < 0 || _start > end)
        {
            throw new ArgumentException("The struct input starts beyond its end.", nameof(stream));
        }

        _data = default;
        _scratch = scratch;
        _stream = stream;
        _length = end - _start;
        _position = 0;
        _hasPeekedByte = false;
        _peekedByte = 0;
    }

    /// <summary>Gets the consumed byte offset relative to the original incoming position.</summary>
    internal readonly long Position => _position;

    /// <summary>Gets the unconsumed bytes in the captured encoded extent.</summary>
    internal readonly long Remaining => _length - _position;

    /// <summary>Reads the next symbol type without advancing the logical grammar position.</summary>
    /// <returns>The pending type byte, retained until the next scalar read consumes it.</returns>
    internal byte PeekByte()
    {
        if (_stream is null)
        {
            return _data[(int)_position];
        }

        if (!_hasPeekedByte)
        {
            _stream.ReadExactly(_scratch[..1]);
            _peekedByte = _scratch[0];
            _hasPeekedByte = true;
        }
        return _peekedByte;
    }

    /// <summary>Consumes one bounded scalar, borrowing span bytes or filling the fixed stream scratch.</summary>
    /// <param name="length">Scalar width, at most twelve bytes.</param>
    /// <returns>The borrowed scalar window, valid until the next cursor read.</returns>
    /// <exception cref="InvalidDataException">The scalar exceeds the remaining captured extent.</exception>
    internal ReadOnlySpan<byte> Slice(int length)
    {
        if (length > Remaining)
        {
            throw new InvalidDataException($"truncated value at 0x{_position:X}");
        }

        if (_stream is null)
        {
            var slice = _data.Slice((int)_position, length);
            _position += length;
            return slice;
        }

        var target = _scratch[..length];
        if (_hasPeekedByte)
        {
            target[0] = _peekedByte;
            _stream.ReadExactly(target[1..]);
            _hasPeekedByte = false;
        }
        else
        {
            _stream.ReadExactly(target);
        }
        _position += length;
        return target;
    }

    /// <summary>Consumes a null-terminated Latin-1 string without retaining its encoded bytes.</summary>
    /// <returns>The decoded string, using the same one-byte mapping as the original span parser.</returns>
    /// <exception cref="InvalidDataException">The captured extent has no terminator or exceeds supported string length.</exception>
    internal string ReadCString()
    {
        if (_stream is null)
        {
            var remaining = _data[(int)_position..];
            var end = remaining.IndexOf((byte)0);
            if (end < 0)
            {
                throw new InvalidDataException($"unterminated string at 0x{_position:X}");
            }

            var value = Encoding.Latin1.GetString(remaining[..end]);
            _position += end + 1;
            return value;
        }

        Span<byte> window = stackalloc byte[StringWindowLength];
        long scanned = 0;
        while (scanned < Remaining)
        {
            var requested = (int)Math.Min(window.Length, Remaining - scanned);
            var read = _stream.Read(window[..requested]);
            if (read == 0)
            {
                throw new EndOfStreamException("The borrowed struct input ended before its captured extent.");
            }

            var end = window[..read].IndexOf((byte)0);
            if (end >= 0)
            {
                var length = scanned + end;
                if (length > int.MaxValue)
                {
                    throw new InvalidDataException("serialized string exceeds the supported length");
                }

                _stream.Position = _start + _position;
                var value = string.Create((int)length, _stream, FillLatin1String);
                _position += length + 1;
                _stream.Position = _start + _position;
                return value;
            }
            scanned += read;
        }

        throw new InvalidDataException($"unterminated string at 0x{_position:X}");
    }

    /// <summary>Fills the result string directly from bounded encoded windows with the Latin-1 byte mapping.</summary>
    /// <param name="characters">The newly allocated result string's character storage.</param>
    /// <param name="stream">Borrowed input reset to the string's first encoded byte.</param>
    private static void FillLatin1String(Span<char> characters, Stream stream)
    {
        Span<byte> window = stackalloc byte[StringWindowLength];
        var position = 0;
        while (position < characters.Length)
        {
            var count = Math.Min(window.Length, characters.Length - position);
            stream.ReadExactly(window[..count]);
            for (var index = 0; index < count; index++)
            {
                characters[position + index] = (char)window[index];
            }
            position += count;
        }
    }
}
