using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains one numeric companion selection while borrowing its separately owned original primary.</summary>
/// <remarks>
///     The enclosing archive serializes access and retires this holder before its primary. Listing and extraction
///     borrow the original chunks; explicit array callers retain the existing weakly cached 64 MiB join limit.
/// </remarks>
internal sealed class JamdatArchivePreparation : IAsyncDisposable
{
    private readonly Stream _source;
    private readonly string _path;
    private readonly Func<string, Stream>? _openCompanion;
    private RetainedArchiveCompanion[]? _companions;
    private MediaInputOwner? _companionOwner;
    private IReadOnlyList<Stream>? _chunks;
    private WeakReference<byte[]>? _data;
    private bool _closing;

    /// <summary>Creates the future companion owner without discovery, opening or reading.</summary>
    /// <param name="source">Readable, seekable primary borrowed from the enclosing archive owner.</param>
    /// <param name="path">Original game.0 path used only for the existing numeric selection.</param>
    /// <param name="openCompanion">Optional opener at the existing companion capture boundary.</param>
    internal JamdatArchivePreparation(Stream source, string path, Func<string, Stream>? openCompanion = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("JAMDAT primary must be readable and seekable.", nameof(source));
        }
        _source = source;
        _path = path;
        _openCompanion = openCompanion;
    }

    /// <summary>The exact original numeric companion paths, published once selection succeeds.</summary>
    internal IReadOnlyList<string> CompanionPaths { get; private set; } = Array.Empty<string>();

    /// <summary>Returns the same complete captured numeric chunk set without joining its payloads.</summary>
    /// <param name="token">Cancels before discovery, between captures and before publishing the completed set.</param>
    /// <returns>Original streams in numeric order, borrowed until the enclosing archive retires this holder.</returns>
    /// <remarks>Discovery runs once and every holder is owned before any companion opens. A successful open
    /// remains retained even after cancellation; retries reuse those exact streams and never rediscover names.</remarks>
    internal IReadOnlyList<Stream> GetChunks(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        token.ThrowIfCancellationRequested();
        if (_chunks is not null)
        {
            return _chunks;
        }
        if (_companions is null)
        {
            var paths = JamdatArchive.GetChunkPaths(_source, _path);
            var companions = paths.Skip(1).Select(static path => new RetainedArchiveCompanion(path)).ToArray();
            _companionOwner = new MediaInputOwner(companions);
            _companions = companions;
            CompanionPaths = Array.AsReadOnly(companions.Select(static companion => companion.Path).ToArray());
        }
        var chunks = new Stream[_companions.Length + 1];
        chunks[0] = _source;
        for (var index = 0; index < _companions.Length; index++)
        {
            chunks[index + 1] = _companions[index].Open(_openCompanion, token);
        }
        token.ThrowIfCancellationRequested();
        _chunks = Array.AsReadOnly(chunks);
        return _chunks;
    }

    /// <summary>Preserves explicit joined-array compatibility over the same original captured chunk set.</summary>
    /// <param name="token">Cancels capture admission and publication around the existing synchronous join.</param>
    /// <returns>The unchanged bounded joined bytes, weakly cached after the caller releases its strong reference.</returns>
    /// <remarks>Retained listing and extraction use <see cref="GetChunks"/> instead. The existing array grammar
    /// and whole-copy behavior remain available to consumers that explicitly require this representation.</remarks>
    internal byte[] GetData(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        token.ThrowIfCancellationRequested();
        if (_data is not null && _data.TryGetTarget(out var cached))
        {
            return cached;
        }
        var data = JamdatArchive.ReadData(GetChunks(token));
        token.ThrowIfCancellationRequested();
        _data = new WeakReference<byte[]>(data);
        return data;
    }

    /// <summary>Closes preparation and retries retained companions before the enclosing owner releases its primary.</summary>
    /// <returns>The current companion retirement attempt; successful source closes are not repeated.</returns>
    public async ValueTask DisposeAsync()
    {
        _closing = true;
        if (_companionOwner is not null)
        {
            await _companionOwner.DisposeAsync().ConfigureAwait(false);
        }
        _chunks = null;
        _data = null;
    }
}
