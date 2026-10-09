namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains one original companion path and its lazily opened or already supplied stream.</summary>
/// <remarks>The archive owner serializes opening, use and retirement. A failed release keeps the same stream for retry.</remarks>
internal sealed class RetainedArchiveCompanion : IAsyncDisposable
{
    private Stream? _source;
    private bool _closing;

    /// <summary>Captures the original path and takes a supplied stream only after validating its capabilities.</summary>
    /// <param name="path">The exact discovered companion path; lazy opening never repeats discovery.</param>
    /// <param name="source">Optional readable, seekable stream transferred only when construction succeeds.</param>
    internal RetainedArchiveCompanion(string path, Stream? source = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (source is not null && (!source.CanRead || !source.CanSeek))
        {
            throw new ArgumentException("Archive companion must be readable and seekable.", nameof(source));
        }
        Path = path;
        _source = source;
    }

    /// <summary>The original path used for discovery identity, provenance and lazy opening.</summary>
    internal string Path { get; }

    /// <summary>The currently retained stream, exposed only for ownership validation without opening it.</summary>
    internal Stream? OpenedSource => _source;

    /// <summary>Rejects a retired or externally closed holder before ownership transfers to an archive root.</summary>
    internal void ValidateForTransfer()
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        if (_source is not null && (!_source.CanRead || !_source.CanSeek))
        {
            throw new ArgumentException("Archive companion must remain readable and seekable.");
        }
    }

    /// <summary>Returns the exact supplied or first opened stream and retains it even if post-open cancellation occurs.</summary>
    /// <param name="token">Cancels before opening and after capturing any newly opened stream.</param>
    /// <returns>The borrowed companion stream, never reopened after successful acquisition.</returns>
    internal Stream Open(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        token.ThrowIfCancellationRequested();
        _source ??= File.OpenRead(Path);
        token.ThrowIfCancellationRequested();
        return _source;
    }

    /// <summary>Closes opening admission and releases the same retained stream, preserving failures for explicit retry.</summary>
    /// <returns>The current serialized retirement attempt; successful retirement is not repeated.</returns>
    public async ValueTask DisposeAsync()
    {
        _closing = true;
        if (_source is { } source)
        {
            await source.DisposeAsync().ConfigureAwait(false);
            _source = null;
        }
    }
}
