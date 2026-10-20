namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>
///     One lazy, immutable ROM-audio snapshot owned by a UI parent. Disposing a
///     scan cancels its in-flight work and releases the cached catalog; an older
///     selection cannot populate a replacement parent's cache.
/// </summary>
internal sealed class N64RomAudioSession : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Func<AssetSource, CancellationToken, N64RomAudioCatalog> _load;
    private readonly SemaphoreSlim _loadGate = new(1, 1);
    private readonly AssetSource _source;
    private readonly Lock _sync = new();
    private N64RomAudioCatalog? _catalog;
    private bool _disposed;

    internal N64RomAudioSession(AssetSource source)
        : this(source, static (asset, token) =>
        {
            token.ThrowIfCancellationRequested();
            return asset.FileSystemPath is { } path
                ? N64RomAudioCatalog.Open(path, token)
                : N64RomAudioCatalog.Open(asset.ReadBytes(), token);
        })
    {
    }

    internal N64RomAudioSession(AssetSource source,
        Func<AssetSource, CancellationToken, N64RomAudioCatalog> load)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(load);
        _source = source;
        _load = load;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _catalog = null;
            _lifetime.Cancel();
            _lifetime.Dispose();
        }
        // The gate can still have a waiter or an active loader which must
        // release it. It owns no external resource unless AvailableWaitHandle
        // is requested (this class never requests it).
    }

    internal N64RomAudioCatalog GetCatalog(CancellationToken cancellationToken = default)
    {
        using var linked = Link(cancellationToken);
        return GetCatalogCore(linked.Token);
    }

    internal IReadOnlyList<N64RomAudioEntry> Enumerate(CancellationToken cancellationToken = default)
    {
        using var linked = Link(cancellationToken);
        var entries = GetCatalogCore(linked.Token).Enumerate(linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        return entries;
    }

    internal N64RomAudioRenderResult Render(N64RomAudioEntryId id,
        CancellationToken cancellationToken = default)
    {
        using var linked = Link(cancellationToken);
        var rendered = GetCatalogCore(linked.Token).Render(id, linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        return rendered;
    }

    /// <summary>Retains the linked session lifetime through eager admission and synchronous publication of every PCM block.</summary>
    internal void ConsumePreparedRender(N64RomAudioEntryId id,
        Action<N64RomAudioPreparedRender, CancellationToken> consume, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(consume);
        using var linked = Link(cancellationToken);
        var prepared = GetCatalogCore(linked.Token).PrepareRender(id, linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        consume(prepared, linked.Token);
    }

    private N64RomAudioCatalog GetCatalogCore(CancellationToken cancellationToken)
    {
        _loadGate.Wait(cancellationToken);
        try
        {
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_catalog != null)
                {
                    return _catalog;
                }
            }

            var catalog = _load(_source, cancellationToken);
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_disposed)
                {
                    throw new OperationCanceledException("The ROM audio scan was released.");
                }

                return _catalog = catalog;
            }
        }
        finally
        {
            _loadGate.Release();
        }
    }

    private CancellationTokenSource Link(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            return CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        }
    }
}
