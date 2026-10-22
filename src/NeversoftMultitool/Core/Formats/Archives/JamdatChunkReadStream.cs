// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Provides the JAMDAT loader's fixed numbered-chunk coordinates without joining member payloads.</summary>
/// <remarks>The caller owns and serializes the captured chunks through every read and this cursor's retirement.
/// This format adapter never discovers paths, opens companions, closes borrowed chunks or snapshots payloads.
/// Reads restore each original chunk position through Shared's bounded borrowed range.</remarks>
internal sealed class JamdatChunkReadStream : Stream
{
    private readonly Stream[] _chunks;
    private readonly int _chunkSize;
    private readonly int _length;
    private readonly CancellationToken _lifetime;
    private long _position;
    private bool _disposed;

    /// <summary>Captures exact numeric stream references and validates every extent before exposing coordinates.</summary>
    /// <param name="capturedChunks">Original readable, seekable chunks in game.0, game.1, ... order.</param>
    /// <param name="token">Cancels admission and subsequent reads, independently of ownership of its originals.</param>
    /// <exception cref="InvalidDataException">The original header, chunk count or an exact extent is invalid.</exception>
    /// <exception cref="ArgumentException">A borrowed chunk cannot read and seek.</exception>
    /// <remarks>At most 16384 references are retained; the 64 MiB format limit is not a payload allocation.
    /// Logical position and length remain available after cancellation so Shared can restore borrowed cursors.</remarks>
    internal JamdatChunkReadStream(IReadOnlyList<Stream> capturedChunks, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(capturedChunks);
        token.ThrowIfCancellationRequested();
        if (capturedChunks.Count is 0 or > 16384)
        {
            throw new InvalidDataException("JAMDAT captured chunk count exceeds its stream bounds.");
        }
        _chunks = new Stream[capturedChunks.Count];
        for (var index = 0; index < _chunks.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            _chunks[index] = capturedChunks[index];
        }
        (_chunkSize, _length) = JamdatArchive.ValidateCapturedChunks(_chunks, token);
        _lifetime = token;
    }

    /// <summary>Whether this borrowed cursor remains open for reads.</summary>
    public override bool CanRead => !_disposed;
    /// <summary>Whether this borrowed cursor remains open for bounded seeking.</summary>
    public override bool CanSeek => !_disposed;
    /// <summary>False because numbered game resources are immutable inputs.</summary>
    public override bool CanWrite => false;

    /// <summary>The validated original joined extent, never expanded by later source changes.</summary>
    public override long Length { get { ThrowIfDisposed(); return _length; } }

    /// <summary>The independent position in the original joined coordinates, including exact EOF.</summary>
    public override long Position
    {
        get { ThrowIfDisposed(); return _position; }
        set
        {
            ThrowIfDisposed();
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, _length);
            _position = value;
        }
    }

    /// <summary>Reads a caller-owned array segment through the same bounded span path.</summary>
    /// <param name="buffer">The destination.</param><param name="offset">Its first destination index.</param>
    /// <param name="count">The maximum requested byte count.</param><returns>The observed byte count.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Reads at most the current physical chunk, preserving its original position even on failure.</summary>
    /// <param name="buffer">The caller-owned destination.</param>
    /// <returns>A bounded count, possibly short at a chunk boundary, or zero at joined EOF.</returns>
    public override int Read(Span<byte> buffer)
    {
        ThrowIfUnavailable();
        if (buffer.IsEmpty || _position == _length)
        {
            return 0;
        }
        var index = (int)(_position / _chunkSize);
        var offset = _position % _chunkSize;
        var count = (int)Math.Min(buffer.Length, Math.Min(_chunkSize - offset, _length - _position));
        using var input = new BorrowedReadOnlyRangeStream(_chunks[index], offset, count, _lifetime);
        var read = input.Read(buffer[..count]);
        _position += read;
        return read;
    }

    /// <summary>Reads one byte without allocating a payload buffer.</summary>
    /// <returns>The original byte or -1 at the validated joined EOF.</returns>
    public override int ReadByte()
    {
        Span<byte> value = stackalloc byte[1];
        return Read(value) == 0 ? -1 : value[0];
    }

    /// <summary>Reads asynchronously into a caller-owned array using the same bounded chunk selection.</summary>
    /// <param name="buffer">The destination.</param><param name="offset">Its first destination index.</param>
    /// <param name="count">The maximum requested byte count.</param><param name="cancellationToken">Cancels this read.</param>
    /// <returns>The observed byte count after restoring the original chunk position.</returns>
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ValidateBufferArguments(buffer, offset, count);
        return ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
    }

    /// <summary>Forwards one bounded asynchronous read without transferring the original chunk's lifetime.</summary>
    /// <param name="buffer">The caller-owned destination.</param><param name="cancellationToken">Cancels this read.</param>
    /// <returns>The count after Shared restores the borrowed chunk, without advancing on failure.</returns>
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ThrowIfUnavailable();
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty || _position == _length)
        {
            return 0;
        }
        var index = (int)(_position / _chunkSize);
        var offset = _position % _chunkSize;
        var count = (int)Math.Min(buffer.Length, Math.Min(_chunkSize - offset, _length - _position));
        using var input = new BorrowedReadOnlyRangeStream(_chunks[index], offset, count, _lifetime);
        var read = await input.ReadAsync(buffer[..count], cancellationToken).ConfigureAwait(false);
        _position += read;
        return read;
    }

    /// <summary>Moves only this cursor within the validated original coordinate range.</summary>
    /// <param name="offset">The requested displacement.</param><param name="origin">Its reference position.</param>
    /// <returns>The new joined position.</returns><exception cref="IOException">The requested position escapes the range.</exception>
    public override long Seek(long offset, SeekOrigin origin)
    {
        ThrowIfDisposed();
        var start = origin switch
        {
            SeekOrigin.Begin => 0,
            SeekOrigin.Current => _position,
            SeekOrigin.End => _length,
            _ => throw new ArgumentException("Unknown seek origin.", nameof(origin))
        };
        long position;
        try { position = checked(start + offset); }
        catch (OverflowException failure) { throw new IOException("The seek escapes the JAMDAT stream.", failure); }
        if (position < 0 || position > _length)
        {
            throw new IOException("The seek escapes the JAMDAT stream.");
        }
        _position = position;
        return position;
    }

    /// <summary>Checks cursor lifetime; this read-only cursor has no output buffer.</summary>
    public override void Flush() => ThrowIfDisposed();
    /// <summary>Rejects changing a game resource extent.</summary><param name="value">The unsupported requested length.</param>
    public override void SetLength(long value) => throw new NotSupportedException("JAMDAT chunks are read-only.");
    /// <summary>Rejects writes without modifying original chunks.</summary>
    /// <param name="buffer">Unsupported bytes.</param><param name="offset">Unsupported offset.</param>
    /// <param name="count">Unsupported count.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("JAMDAT chunks are read-only.");

    /// <summary>Closes only this cursor; every original chunk remains owned by the caller.</summary>
    /// <param name="disposing">Whether explicit managed disposal was requested.</param>
    protected override void Dispose(bool disposing)
    {
        _disposed = true;
        base.Dispose(disposing);
    }

    /// <summary>Rejects operations after retirement or cancellation of this borrowed cursor's lifetime.</summary>
    private void ThrowIfUnavailable()
    {
        ThrowIfDisposed();
        _lifetime.ThrowIfCancellationRequested();
    }

    /// <summary>Keeps logical metadata usable during read cancellation and rejects it only after cursor retirement.</summary>
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);
}
