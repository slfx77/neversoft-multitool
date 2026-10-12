namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Observes bounded metadata reads, unknown-length preparation and retryable cursor ownership.</summary>
internal sealed class LatePlatformAudioTestStream : Stream
{
    private readonly MemoryStream _input;
    private readonly bool _seekable;
    private readonly Func<long, int, bool>? _allowRead;

    /// <summary>Creates an independently owned cursor with optional strict readable metadata ranges.</summary>
    /// <param name="bytes">The synthetic encoded bytes, including an optional prefix.</param>
    /// <param name="seekable">Whether length and position access are supported.</param>
    /// <param name="allowRead">Rejects attempts to read uninterpreted payload bodies.</param>
    /// <param name="initialPosition">The original source-relative start of the asset range.</param>
    internal LatePlatformAudioTestStream(byte[] bytes, bool seekable = true,
        Func<long, int, bool>? allowRead = null, int initialPosition = 0)
    {
        _input = new MemoryStream(bytes, writable: false) { Position = initialPosition };
        _seekable = seekable;
        _allowRead = allowRead;
    }

    /// <summary>Gets actual source bytes read.</summary>
    internal long BytesRead { get; private set; }

    /// <summary>Gets the largest requested source buffer.</summary>
    internal int MaximumRequestedBytes { get; private set; }

    /// <summary>Gets forbidden metadata accesses on a forward-only cursor.</summary>
    internal int MetadataReads { get; private set; }

    /// <summary>Gets or sets a synthetic length for proving existing signed-size admission without allocating it.</summary>
    internal long? DeclaredLength { get; init; }

    /// <summary>Gets successful cursor retirement.</summary>
    internal bool Closed { get; private set; }

    /// <summary>Gets actual close attempts, including failures.</summary>
    internal int DisposeAttempts { get; private set; }

    /// <summary>Gets or sets an original read failure.</summary>
    internal Exception? ReadFailure { get; init; }

    /// <summary>Gets or sets an independent close failure.</summary>
    internal Exception? CloseFailure { get; init; }

    /// <summary>Gets or sets how many close attempts must fail.</summary>
    internal int CloseFailuresRemaining { get; set; }

    /// <summary>Gets or sets the callback invoked after each actual read.</summary>
    internal Action? AfterRead { get; init; }

    /// <summary>Gets or sets an observer invoked before each actual close attempt.</summary>
    internal Action? BeforeClose { get; init; }

    /// <summary>Whether the independently owned cursor remains readable.</summary>
    public override bool CanRead => !Closed;

    /// <summary>Whether parser coordinates may be read or assigned.</summary>
    public override bool CanSeek => !Closed && _seekable;

    /// <summary>False because fixture bytes are immutable.</summary>
    public override bool CanWrite => false;

    /// <summary>Gets length only for seekable inputs, exposing forbidden forward-only metadata access.</summary>
    /// <exception cref="NotSupportedException">A forward-only cursor's length was requested.</exception>
    public override long Length
    {
        get
        {
            RequireSeeking();
            return DeclaredLength ?? _input.Length;
        }
    }

    /// <summary>Gets or assigns position only for seekable inputs.</summary>
    /// <exception cref="NotSupportedException">Forward-only positioning was attempted.</exception>
    public override long Position
    {
        get
        {
            RequireSeeking();
            return _input.Position;
        }
        set
        {
            RequireSeeking();
            _input.Position = value;
        }
    }

    /// <summary>Validates an array range and delegates the same bounded read.</summary>
    /// <param name="buffer">The destination.</param>
    /// <param name="offset">The destination offset.</param>
    /// <param name="count">The requested maximum length.</param>
    /// <returns>The bytes read.</returns>
    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    /// <summary>Rejects body reads and supplies deliberately short reads to exercise exact metadata completion.</summary>
    /// <param name="buffer">The bounded destination.</param>
    /// <returns>At most seven bytes for seekable cursors, or the requested bounded preparation chunk.</returns>
    /// <exception cref="IOException">The supplied source failure or forbidden payload-body access occurred.</exception>
    public override int Read(Span<byte> buffer)
    {
        if (ReadFailure is { } failure)
        {
            throw failure;
        }
        if (_allowRead is not null && !_allowRead(_input.Position, buffer.Length))
        {
            throw new IOException("Metadata attempted an uninterpreted payload-body read.");
        }
        MaximumRequestedBytes = Math.Max(MaximumRequestedBytes, buffer.Length);
        var read = _input.Read(_seekable ? buffer[..Math.Min(buffer.Length, 7)] : buffer);
        BytesRead += read;
        AfterRead?.Invoke();
        return read;
    }

    /// <summary>Moves only a seekable original cursor.</summary>
    /// <param name="offset">The requested relative offset.</param>
    /// <param name="origin">The reference coordinate.</param>
    /// <returns>The resulting source position.</returns>
    public override long Seek(long offset, SeekOrigin origin)
    {
        RequireSeeking();
        return _input.Seek(offset, origin);
    }

    /// <summary>Performs no work on this read-only fixture.</summary>
    public override void Flush() { }

    /// <summary>Rejects modification of immutable fixture bytes.</summary>
    /// <param name="value">The forbidden new length.</param>
    /// <exception cref="NotSupportedException">Fixture writes are unsupported.</exception>
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>Rejects modification of immutable fixture bytes.</summary>
    /// <param name="buffer">The forbidden payload.</param>
    /// <param name="offset">Its start.</param>
    /// <param name="count">Its length.</param>
    /// <exception cref="NotSupportedException">Fixture writes are unsupported.</exception>
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Retains the same cursor across requested close failures and closes it exactly once on success.</summary>
    /// <param name="disposing">Whether managed retirement was requested.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !Closed)
        {
            DisposeAttempts++;
            BeforeClose?.Invoke();
            if (CloseFailuresRemaining > 0 && CloseFailure is { } failure)
            {
                CloseFailuresRemaining--;
                throw failure;
            }
            _input.Dispose();
            Closed = true;
        }
        base.Dispose(disposing);
    }

    /// <summary>Records and rejects forward-only metadata accesses.</summary>
    /// <exception cref="NotSupportedException">The cursor cannot seek.</exception>
    private void RequireSeeking()
    {
        if (!_seekable)
        {
            MetadataReads++;
            throw new NotSupportedException("Forward-only metadata is unavailable.");
        }
    }
}
