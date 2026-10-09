namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Random-access PAK coordinates backed by borrowed bytes or one borrowed seekable stream.</summary>
/// <remarks>Stream parsing uses one 64 KiB cache. Returned spans remain valid only until the next read.</remarks>
internal sealed class PakArchiveData : IDisposable
{
    private const int WindowSize = 64 * 1024;
    private Stream? _source;
    private byte[]? _bytes;
    private byte[]? _window;
    private long _windowStart;
    private int _windowCount;
    private MemoryStream? _memoryStream;
    private bool _disposed;

    /// <summary>Captures the length of an exclusively accessed borrowed stream without reading its payload.</summary>
    /// <param name="source">An already validated readable, seekable stream that remains caller-owned.</param>
    internal PakArchiveData(Stream source)
    {
        _source = source;
        Length = source.Length;
    }

    /// <summary>Views existing raw or decoded bytes without copying them.</summary>
    /// <param name="bytes">The coordinate buffer, which must remain unchanged while the view is in use.</param>
    internal PakArchiveData(byte[] bytes)
    {
        _bytes = bytes;
        Length = bytes.LongLength;
    }

    /// <summary>The length of this raw or decoded coordinate space.</summary>
    internal long Length { get; }

    /// <summary>Reads a small parser field, refilling at most one bounded cache when needed.</summary>
    /// <param name="offset">The absolute field offset in these raw or decoded coordinates.</param>
    /// <param name="count">The bounded field size; current parser fields are at most 160 bytes.</param>
    /// <returns>A borrowed span valid until the next read or disposal of this view.</returns>
    internal ReadOnlySpan<byte> ReadSpan(long offset, int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (offset < 0 || offset > Length || count > Length - offset)
        {
            throw new EndOfStreamException("PAK field extends past the captured input length.");
        }
        if (_bytes is not null)
        {
            return _bytes.AsSpan((int)offset, count);
        }
        if (count > WindowSize)
        {
            throw new ArgumentOutOfRangeException(nameof(count), "PAK parser fields must fit the bounded cache.");
        }
        if (_window is null || offset < _windowStart || offset - _windowStart > _windowCount - count)
        {
            _window ??= new byte[WindowSize];
            _windowCount = 0;
            _windowStart = offset;
            var available = (int)Math.Min(WindowSize, Length - offset);
            var source = _source!;
            source.Position = offset;
            source.ReadExactly(_window.AsSpan(0, available));
            _windowCount = available;
        }
        return _window.AsSpan((int)(offset - _windowStart), count);
    }

    /// <summary>Buffers a wrapper candidate for the existing whole-file codecs after the raw-table probe fails.</summary>
    /// <returns>The complete original bytes, retaining the existing codec buffering policy.</returns>
    internal byte[] ReadAllBytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_bytes is not null)
        {
            return _bytes;
        }
        var source = _source!;
        source.Position = 0;
        using var output = new MemoryStream();
        source.CopyTo(output, WindowSize);
        return output.ToArray();
    }

    /// <summary>Returns the same borrowed raw cursor or a private read-only cursor over decoded bytes.</summary>
    /// <returns>A cursor borrowed for bounded extraction; callers must not dispose it.</returns>
    internal Stream GetPayloadStream()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _source ?? (_memoryStream ??= new MemoryStream(_bytes!, false));
    }

    /// <summary>Releases only the private cache and memory cursor, leaving every borrowed original open.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _memoryStream?.Dispose();
        _memoryStream = null;
        _window = null;
        _bytes = null;
        _source = null;
        _disposed = true;
    }
}
