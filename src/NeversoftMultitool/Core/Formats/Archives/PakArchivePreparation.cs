namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains PAK parsing coordinates and any decoded wrapper buffers without owning original inputs.</summary>
/// <remarks>
///     Capture this holder before initialization so failed preparation remains reachable for cleanup.
///     Callers serialize initialization, metadata, extraction and disposal with their existing input owner.
///     Wrapped inputs retain decoded buffers; Deflate reads original streams directly while LZSS retains its
///     existing whole-file buffering. Raw inputs use a bounded parser cache.
/// </remarks>
internal sealed class PakArchivePreparation : IDisposable, IAsyncDisposable
{
    private readonly Stream _source;
    private PakArchiveData? _data;
    private PakArchiveData? _companionData;
    private Stream? _companionSource;
    private PakArchive.PakWrapperCodec _codec;
    private bool _isArchive;
    private bool _companionInitialized;
    private bool _disposed;

    /// <summary>Validates borrowed capabilities and the naming path without seeking, reading or inspecting length.</summary>
    /// <param name="source">The separately owned readable, seekable primary retained through preparation disposal.</param>
    /// <param name="originalPath">The original name supplying platform semantics and the extraction directory stem.</param>
    internal PakArchivePreparation(Stream source, string originalPath)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(originalPath);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("PAK input must be readable and seekable.", nameof(source));
        }
        _source = source;
        OriginalPath = originalPath;
    }

    /// <summary>The original path used for platform semantics and output names, never reopened by this holder.</summary>
    internal string OriginalPath { get; }

    /// <summary>Whether primary probing and any necessary wrapper decode completed successfully.</summary>
    internal bool IsInitialized { get; private set; }

    /// <summary>The captured primary table verdict; false does not prohibit legacy empty direct extraction.</summary>
    internal bool IsArchive
    {
        get
        {
            EnsureInitialized();
            return _isArchive;
        }
    }

    /// <summary>The raw or decoded primary coordinate space, available only after initialization.</summary>
    internal PakArchiveData Data
    {
        get
        {
            EnsureInitialized();
            return _data!;
        }
    }

    /// <summary>Probes the bounded raw view first, then borrows Deflate input or retains the existing LZSS fallback.</summary>
    internal void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsInitialized)
        {
            return;
        }
        _source.Position = 0;
        _data ??= new PakArchiveData(_source);
        if (PakArchive.IsPakTable(_data))
        {
            _isArchive = true;
        }
        else
        {
            var (decoded, codec) = PakArchive.DecodeWrapper(_source);
            if (codec != PakArchive.PakWrapperCodec.None)
            {
                _data.Dispose();
                _data = new PakArchiveData(decoded);
            }
            _codec = codec;
            _isArchive = codec != PakArchive.PakWrapperCodec.None;
        }
        IsInitialized = true;
    }

    /// <summary>Prepares the exact captured companion lazily and reuses its raw or decoded coordinates.</summary>
    /// <param name="companion">The separately owned captured companion, or null when no companion was selected.</param>
    /// <returns>The retained data view, or null for absent and historical short-stub companions.</returns>
    /// <remarks>Companions of at most 32 bytes retain their historical absent-data meaning.</remarks>
    internal PakArchiveData? GetCompanion(Stream? companion)
    {
        EnsureInitialized();
        if (companion is null)
        {
            return null;
        }
        if (_companionSource is not null && !ReferenceEquals(_companionSource, companion))
        {
            throw new ArgumentException("PAK preparation cannot switch its captured companion.", nameof(companion));
        }
        if (_companionInitialized)
        {
            return _companionData;
        }
        if (!companion.CanRead || !companion.CanSeek)
        {
            throw new ArgumentException("PAK companion must be readable and seekable.", nameof(companion));
        }
        _companionSource = companion;
        companion.Position = 0;
        _companionData ??= new PakArchiveData(companion);
        if (_companionData.Length <= 32)
        {
            _companionData.Dispose();
            _companionData = null;
        }
        else if (_codec != PakArchive.PakWrapperCodec.None)
        {
            byte[] decoded;
            if (_codec == PakArchive.PakWrapperCodec.Deflate)
            {
                companion.Position = 0;
                if (!PakArchive.TryInflate(companion, out decoded))
                {
                    throw new InvalidDataException(
                        "PAK companion .pab did not inflate with the archive's deflate wrapper.");
                }
            }
            else
            {
                decoded = PakArchive.DecodeCompanion(_companionData.ReadAllBytes(), _codec);
            }
            _companionData.Dispose();
            _companionData = new PakArchiveData(decoded);
        }
        _companionInitialized = true;
        return _companionData;
    }

    /// <summary>Rejects use after retirement or before the primary preparation has completed.</summary>
    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsInitialized)
        {
            throw new InvalidOperationException("The PAK input has not completed preparation.");
        }
    }

    /// <summary>Releases private views and decoded buffers; original streams stay with their responsible owner.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _companionData?.Dispose();
        _companionData = null;
        _data?.Dispose();
        _data = null;
        _companionSource = null;
        _disposed = true;
    }

    /// <summary>Provides owner-compatible retirement without invoking disposal on any borrowed source.</summary>
    /// <returns>A completed task after the private memory resources have been released.</returns>
    public ValueTask DisposeAsync()
    {
        Dispose();
        return ValueTask.CompletedTask;
    }
}
