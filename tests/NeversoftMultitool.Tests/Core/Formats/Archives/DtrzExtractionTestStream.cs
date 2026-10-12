namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Exposes small encoded DTRZ fixtures through short, bounded reads and observable caller ownership.</summary>
internal sealed class DtrzExtractionTestStream : Stream
{
    private readonly MemoryStream _input;
    private readonly int _maximumReadBytes;

    /// <summary>Creates one borrowed original archive with independent actual and requested read bounds.</summary>
    /// <param name="data">Immutable encoded archive bytes retained by the test.</param>
    /// <param name="maximumReadBytes">Maximum bytes returned by an individual source read.</param>
    internal DtrzExtractionTestStream(byte[] data, int maximumReadBytes = 997)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumReadBytes);
        _input = new MemoryStream(data, false);
        _maximumReadBytes = maximumReadBytes;
    }

    /// <summary>Gets or initializes the original failure injected before a payload read.</summary>
    internal IOException? ReadFailure { get; init; }

    /// <summary>Gets or initializes the absolute encoded coordinate at which reads fail.</summary>
    internal long FailureOffset { get; init; } = long.MaxValue;

    /// <summary>Gets or initializes an observer invoked after a nonempty original read.</summary>
    internal Action? AfterRead { get; init; }

    /// <summary>Gets or initializes an observer invoked before successful original cursor retirement.</summary>
    internal Action? BeforeDispose { get; init; }

    /// <summary>Gets the largest requested original source buffer.</summary>
    internal int MaximumRequestedBytes { get; private set; }

    /// <summary>Gets the total bytes read, including directory and member-header validation.</summary>
    internal long BytesRead { get; private set; }

    /// <summary>Gets the exact original coordinate where an injected read failure was observed.</summary>
    internal long? FailureReadPosition { get; private set; }

    /// <summary>Gets the number of successful caller-owned cursor close attempts.</summary>
    internal int DisposeAttempts { get; private set; }

    /// <summary>Gets whether the caller's original cursor has been closed.</summary>
    internal bool Closed { get; private set; }

    /// <summary>Whether the original archive remains readable.</summary>
    public override bool CanRead => !Closed;

    /// <summary>Whether the original archive's validated coordinates remain available.</summary>
    public override bool CanSeek => !Closed;

    /// <summary>False because the encoded original is immutable.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets the complete encoded extent without reading its payload.</summary>
    public override long Length => _input.Length;

    /// <summary>Gets or assigns the original source coordinate.</summary>
    public override long Position
    {
        get => _input.Position;
        set => _input.Position = value;
    }

    /// <summary>Validates an array destination and uses the same bounded original-source read.</summary>
    /// <param name="buffer">Borrowed destination array.</param>
    /// <param name="offset">Destination start.</param>
    /// <param name="count">Requested byte ceiling.</param>
    /// <returns>The actual short read, or zero at EOF.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Reads the unchanged encoded bytes while recording bounded requests and injected failures.</summary>
    /// <param name="buffer">Borrowed destination.</param>
    /// <returns>The actual short read, or zero at EOF.</returns>
    /// <exception cref="InvalidOperationException">An extractor attempts an eager source payload read above 64 KiB.</exception>
    /// <exception cref="IOException">The test's exact original source failure is injected.</exception>
    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(Closed, this);
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        if (buffer.Length > 64 * 1024)
        {
            throw new InvalidOperationException("DTRZ extraction must not request a complete encoded member.");
        }
        if (_input.Position >= FailureOffset && ReadFailure is { } failure)
        {
            FailureReadPosition = _input.Position;
            throw failure;
        }
        var limit = Math.Min(buffer.Length, _maximumReadBytes);
        if (ReadFailure is not null && FailureOffset > _input.Position)
        {
            limit = (int)Math.Min(limit, FailureOffset - _input.Position);
        }
        var read = _input.Read(buffer[..limit]);
        BytesRead += read;
        if (read > 0)
        {
            AfterRead?.Invoke();
        }
        return read;
    }

    /// <summary>Moves validated source coordinates without reading skipped encoded bytes.</summary>
    /// <param name="offset">Movement relative to the selected origin.</param>
    /// <param name="origin">The source coordinate origin.</param>
    /// <returns>The new original coordinate.</returns>
    public override long Seek(long offset, SeekOrigin origin) => _input.Seek(offset, origin);

    /// <summary>Performs no work on immutable original input.</summary>
    public override void Flush() { }

    /// <summary>Rejects resizing the original encoded archive.</summary>
    /// <param name="value">The forbidden replacement length.</param>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects replacing encoded original bytes.</summary>
    /// <param name="buffer">Forbidden replacement bytes.</param>
    /// <param name="offset">Their start.</param>
    /// <param name="count">Their length.</param>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Records only caller retirement after any prerequisite observer permits closure.</summary>
    /// <param name="disposing">Whether managed retirement was requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Closed)
        {
            BeforeDispose?.Invoke();
            _input.Dispose();
            DisposeAttempts++;
            Closed = true;
        }
        base.Dispose(disposing);
    }
}
