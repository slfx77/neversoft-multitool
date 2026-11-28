using System.Buffers;
using System.Text;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Supplies the existing token grammar with borrowed bytes or one bounded encoded-input window.</summary>
/// <remarks>The surrounding parser owns the stream. Byte-backed input retains its original payload for inline structs.</remarks>
internal ref struct QbTokenInput
{
    internal const int WindowSize = 64 * 1024;

    private readonly byte[]? _bytes;
    private readonly BorrowedBinaryReader _reader;
    private byte[]? _window;
    private int _windowStart;
    private int _windowLength;

    /// <summary>Borrows the original array without allocating a window or changing its inline-struct identity.</summary>
    /// <param name="bytes">The existing parser's complete encoded payload.</param>
    /// <param name="cancellationToken">The original parse request when these bytes belong to a nested script body.</param>
    internal QbTokenInput(byte[] bytes, CancellationToken cancellationToken = default)
    {
        _bytes = bytes;
        _reader = new BorrowedBinaryReader(bytes, cancellationToken);
        _window = null;
        _windowStart = 0;
        _windowLength = 0;
        Length = bytes.Length;
    }

    /// <summary>Borrows a captured seekable input and rents one bounded read window.</summary>
    /// <param name="reader">A borrowed reader whose extent already satisfies the parser's original int.MaxValue limit.</param>
    internal QbTokenInput(BorrowedBinaryReader reader)
    {
        _bytes = null;
        _reader = reader;
        _window = ArrayPool<byte>.Shared.Rent(WindowSize);
        _windowStart = 0;
        _windowLength = 0;
        Length = checked((int)reader.Length);
    }

    /// <summary>Gets the encoded extent relative to the parser's captured origin.</summary>
    internal int Length { get; }
    internal CancellationToken CancellationToken => _reader.CancellationToken;

    /// <summary>Gets the unchanged array required only by the original sectioned inline-struct path.</summary>
    /// <exception cref="InvalidOperationException">An inline-struct request is made against the classic stream path.</exception>
    internal byte[] OriginalBytes => _bytes ?? throw new InvalidOperationException(
        "Inline QB structs require their original byte-backed script body.");

    /// <summary>Returns the rented window without releasing the borrowed source cursor.</summary>
    internal void Dispose()
    {
        var window = _window;
        _window = null;
        _windowLength = 0;
        if (window is not null)
        {
            ArrayPool<byte>.Shared.Return(window);
        }
    }

    /// <summary>Reads one token byte without seeking the source again while it lies in the current window.</summary>
    /// <param name="offset">The original payload-relative token offset.</param>
    /// <returns>The encoded byte.</returns>
    internal byte ReadByte(int offset)
    {
        _reader.CheckCancellation();
        if (_bytes is not null)
        {
            return _bytes[offset];
        }

        EnsureWindow(offset);
        return _window![offset - _windowStart];
    }

    /// <summary>Copies an admitted scalar or string range through the current bounded window.</summary>
    /// <param name="offset">The original payload-relative first byte.</param>
    /// <param name="destination">The exact borrowed destination, never retained.</param>
    internal void Read(int offset, scoped Span<byte> destination)
    {
        _reader.CheckCancellation();
        if (_bytes is not null)
        {
            _bytes.AsSpan(offset, destination.Length).CopyTo(destination);
            return;
        }

        if (offset < 0 || offset > Length || destination.Length > Length - offset)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "The token range exceeds the encoded payload.");
        }

        while (!destination.IsEmpty)
        {
            EnsureWindow(offset);
            var withinWindow = offset - _windowStart;
            var count = Math.Min(destination.Length, _windowLength - withinWindow);
            _window.AsSpan(withinWindow, count).CopyTo(destination);
            offset += count;
            destination = destination[count..];
        }
    }

    /// <summary>Decodes an already-admitted token string with the original ASCII replacement behavior.</summary>
    /// <param name="offset">The original payload-relative string start.</param>
    /// <param name="length">The existing grammar's bounded string length.</param>
    /// <returns>The unchanged ASCII text, without applying any trimming policy.</returns>
    internal string ReadAscii(int offset, int length)
    {
        _reader.CheckCancellation();
        if (_bytes is not null)
        {
            return Encoding.ASCII.GetString(_bytes, offset, length);
        }
        if (length == 0)
        {
            return string.Empty;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            Read(offset, buffer.AsSpan(0, length));
            return Encoding.ASCII.GetString(buffer, 0, length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>Searches only the bounded checksum-name lookahead already admitted by the token grammar.</summary>
    /// <param name="offset">The payload-relative first name byte.</param>
    /// <param name="maximumBytes">At most 513 bytes, admitting the original 512-character name plus terminator.</param>
    /// <returns>The first absolute terminator offset, or -1 if the original name would be declined.</returns>
    internal int FindNull(int offset, int maximumBytes)
    {
        _reader.CheckCancellation();
        if (_bytes is not null)
        {
            return Array.IndexOf(_bytes, (byte)0, offset, maximumBytes);
        }

        while (maximumBytes > 0)
        {
            EnsureWindow(offset);
            var withinWindow = offset - _windowStart;
            var count = Math.Min(maximumBytes, _windowLength - withinWindow);
            var index = _window.AsSpan(withinWindow, count).IndexOf((byte)0);
            if (index >= 0)
            {
                return offset + index;
            }
            offset += count;
            maximumBytes -= count;
        }
        return -1;
    }

    /// <summary>Refills only after a read leaves the current window, retaining cancellation and partial-read handling.</summary>
    /// <param name="offset">The next admitted payload-relative byte, strictly before the captured extent.</param>
    /// <exception cref="ObjectDisposedException">The owned read window has been returned.</exception>
    private void EnsureWindow(int offset)
    {
        _reader.CheckCancellation();
        if (_window is null)
        {
            throw new ObjectDisposedException(nameof(QbTokenInput));
        }
        if (offset >= _windowStart && offset - _windowStart < _windowLength)
        {
            return;
        }

        _windowStart = offset;
        _windowLength = Math.Min(WindowSize, Length - offset);
        _reader.Read(offset, _window.AsSpan(0, _windowLength));
    }
}
