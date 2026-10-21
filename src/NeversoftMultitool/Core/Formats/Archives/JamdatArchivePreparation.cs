using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains one numeric companion selection while borrowing its separately owned original primary.</summary>
/// <remarks>
///     The enclosing archive serializes access and retires this holder before its primary. The existing joined
///     representation remains bounded to 64 MiB and weakly cached; this is source capture, not a streaming parser.
/// </remarks>
internal sealed class JamdatArchivePreparation : IAsyncDisposable
{
    private readonly Stream _source;
    private readonly string _path;
    private readonly Func<string, Stream>? _openCompanion;
    private RetainedArchiveCompanion[]? _companions;
    private MediaInputOwner? _companionOwner;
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

    /// <summary>Returns joined bytes through the same original primary and captured companions.</summary>
    /// <param name="token">Cancels before/between capture and before publishing a completed join.</param>
    /// <returns>The unchanged bounded joined coordinate array; it is not retained strongly after the caller releases it.</returns>
    /// <remarks>Directory discovery runs once. Every holder is owned before any companion opens. The inherited
    /// header, extent, join and parser reads are synchronous without a mid-pass cancellation check.</remarks>
    internal byte[] GetData(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        token.ThrowIfCancellationRequested();
        if (_data is not null && _data.TryGetTarget(out var cached))
        {
            return cached;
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
        var data = JamdatArchive.ReadData(chunks);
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
        _data = null;
    }
}
