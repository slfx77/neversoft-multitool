// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains PAK parsing coordinates and private decoded storage without owning original inputs.</summary>
/// <remarks>
///     Capture this holder before initialization so failed preparation remains reachable for cleanup.
///     Callers serialize initialization, metadata, extraction and disposal with their existing input owner.
///     Deflate and LZSS use bounded private snapshots. Raw inputs use
///     a bounded parser cache. Retirement closes views before snapshots and never closes borrowed originals.
/// </remarks>
internal sealed class PakArchivePreparation : IDisposable, IAsyncDisposable
{
    private readonly Stream _source;
    private PakArchiveData? _data;
    private PakArchiveData? _companionData;
    private SeekableInputSnapshot? _snapshot;
    private SeekableInputSnapshot? _companionSnapshot;
    private IAsyncDisposable? _pendingRetirement;
    private Stream? _companionSource;
    private PakArchive.PakWrapperCodec _codec;
    private bool _isArchive;
    private bool _companionInitialized;
    private bool _closing;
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

    /// <summary>The captured wrapper interpretation; raw coordinates retain None.</summary>
    internal PakArchive.PakWrapperCodec WrapperCodec
    {
        get
        {
            EnsureInitialized();
            return _codec;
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

    /// <summary>Prepares the borrowed primary using the existing noncancelable admission policy.</summary>
    internal void Initialize() => Initialize(CancellationToken.None);

    /// <summary>Probes raw coordinates, then validates bounded Deflate and LZSS snapshots in the original order.</summary>
    /// <param name="cancellationToken">Cancels wrapper preparation and final primary admission.</param>
    /// <exception cref="IOException">Original input, temporary storage or rejected-snapshot retirement fails.</exception>
    /// <remarks>Invalid decoded tables retire before the original LZSS fallback; a failed retirement closes admission.</remarks>
    internal void Initialize(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsInitialized)
        {
            return;
        }
        try
        {
            _source.Position = 0;
            _data ??= new PakArchiveData(_source);
            if (PakArchive.IsPakTable(_data, OriginalPath))
            {
                _isArchive = true;
            }
            else
            {
                _data.Dispose();
                _data = null;
                _source.Position = 0;
                _snapshot = PakDeflateSnapshot.TryCreate(_source, cancellationToken);
                if (_snapshot is not null)
                {
                    _data = new PakArchiveData(_snapshot.Stream);
                    if (PakArchive.IsPakTable(_data, OriginalPath))
                    {
                        _codec = PakArchive.PakWrapperCodec.Deflate;
                        _isArchive = true;
                    }
                    else
                    {
                        RetireRejectedSnapshot();
                    }
                }
                if (_codec != PakArchive.PakWrapperCodec.Deflate)
                {
                    _source.Position = 0;
                    _snapshot = PakLzssSnapshot.Create(_source, cancellationToken);
                    _data = new PakArchiveData(_snapshot.Stream);
                    if (PakArchive.IsPakTable(_data, OriginalPath))
                    {
                        _codec = PakArchive.PakWrapperCodec.Lzss;
                        _isArchive = true;
                    }
                    else
                    {
                        RetireRejectedSnapshot();
                        _source.Position = 0;
                        _data = new PakArchiveData(_source);
                    }
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            IsInitialized = true;
        }
        catch (Exception failure)
        {
            _closing |= _snapshot is not null;
            RetainPreparationFailure(failure);
            throw;
        }
    }

    /// <summary>Prepares the borrowed companion using the existing noncancelable admission policy.</summary>
    /// <param name="companion">The separately owned captured companion, or null when none was selected.</param>
    /// <returns>The retained data view, or null for absent and historical short-stub companions.</returns>
    internal PakArchiveData? GetCompanion(Stream? companion) => GetCompanion(companion, CancellationToken.None);

    /// <summary>Prepares the exact captured companion lazily and reuses its raw or decoded coordinates.</summary>
    /// <param name="companion">The separately owned captured companion, or null when no companion was selected.</param>
    /// <param name="cancellationToken">Cancels bounded companion decoding before its coordinates are admitted.</param>
    /// <returns>The retained data view, or null for absent and historical short-stub companions.</returns>
    /// <remarks>Companions of at most 32 bytes retain their historical absent-data meaning.</remarks>
    internal PakArchiveData? GetCompanion(Stream? companion, CancellationToken cancellationToken)
    {
        EnsureInitialized();
        cancellationToken.ThrowIfCancellationRequested();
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
        try
        {
            _companionSource = companion;
            companion.Position = 0;
            _companionData ??= new PakArchiveData(companion);
            if (_companionData.Length <= 32)
            {
                _companionData.Dispose();
                _companionData = null;
            }
            else if (_codec == PakArchive.PakWrapperCodec.Deflate)
            {
                companion.Position = 0;
                _companionSnapshot = PakDeflateSnapshot.TryCreate(companion, cancellationToken);
                if (_companionSnapshot is null)
                {
                    throw new InvalidDataException(
                        "PAK companion .pab did not inflate with the archive's deflate wrapper.");
                }
                _companionData.Dispose();
                _companionData = new PakArchiveData(_companionSnapshot.Stream);
            }
            else if (_codec != PakArchive.PakWrapperCodec.None)
            {
                companion.Position = 0;
                _companionSnapshot = PakLzssSnapshot.Create(companion, cancellationToken);
                _companionData.Dispose();
                _companionData = new PakArchiveData(_companionSnapshot.Stream);
            }
            cancellationToken.ThrowIfCancellationRequested();
            _companionInitialized = true;
            return _companionData;
        }
        catch (Exception failure)
        {
            _closing |= _companionSnapshot is not null;
            RetainPreparationFailure(failure);
            throw;
        }
    }

    /// <summary>Reuses the original companion decode bridge without preparing another primary coordinate array.</summary>
    /// <param name="companion">The separately owned captured companion view, borrowed until decoding finishes.</param>
    /// <param name="codec">The wrapper interpretation captured from the original primary.</param>
    /// <returns>The existing decoded coordinates; Deflate reads the original stream and LZSS retains its array fallback.</returns>
    /// <exception cref="ArgumentNullException">The companion view is null.</exception>
    /// <exception cref="InvalidDataException">The selected companion does not inflate with the primary wrapper.</exception>
    internal static byte[] DecodeCompanion(PakArchiveData companion, PakArchive.PakWrapperCodec codec)
    {
        ArgumentNullException.ThrowIfNull(companion);
        if (codec != PakArchive.PakWrapperCodec.Deflate)
        {
            return PakArchive.DecodeCompanion(companion.ReadAllBytes(), codec);
        }
        var source = companion.GetPayloadStream();
        source.Position = 0;
        if (!PakArchive.TryInflate(source, out var decoded))
        {
            throw new InvalidDataException(
                "PAK companion .pab did not inflate with the archive's deflate wrapper.");
        }
        return decoded;
    }

    /// <summary>Closes rejected decoded coordinates before their snapshot, retaining failed cleanup for retry.</summary>
    /// <exception cref="Exception">Snapshot retirement fails and closes further preparation admission.</exception>
    private void RetireRejectedSnapshot()
    {
        _data?.Dispose();
        _data = null;
        try
        {
            _snapshot!.Dispose();
            _snapshot = null;
        }
        catch
        {
            _closing = true;
            throw;
        }
    }

    /// <summary>Rejects use after retirement or before the primary preparation has completed.</summary>
    private void EnsureInitialized()
    {
        ObjectDisposedException.ThrowIf(_closing, this);
        if (!IsInitialized)
        {
            throw new InvalidOperationException("The PAK input has not completed preparation.");
        }
    }

    /// <summary>Retains already attempted partial-storage cleanup without retrying it or releasing borrowed originals.</summary>
    /// <param name="failure">The original preparation failure and its known completed retirement markers.</param>
    /// <remarks>The same holder is published for explicit retry; no metadata or extraction resumes after failed cleanup.</remarks>
    private void RetainPreparationFailure(Exception failure)
    {
        var pending = AssetInputRetirement.GetRetirement(failure, "PakArchivePreparation.PendingRetirement",
            [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []);
        if (pending is not null)
        {
            _pendingRetirement = pending;
            _closing = true;
        }
        if (_closing)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = this;
        }
    }

    /// <summary>Retires private views and snapshots in order while leaving every original source open.</summary>
    /// <remarks>Failed cleanup closes admission and remains retryable through this same holder.</remarks>
    public void Dispose()
    {
        AssetInputRetirement.RetireOwner(new MediaInputOwner(this));
    }

    /// <summary>Drains marked prerequisites, views and decoded snapshots before marking retirement complete.</summary>
    /// <returns>Completion after private resources retire; a failed stage is retained for explicit retry.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        _closing = true;
        try
        {
            if (_pendingRetirement is not null)
            {
                await _pendingRetirement.DisposeAsync().ConfigureAwait(false);
                _pendingRetirement = null;
            }
            _companionData?.Dispose();
            _companionData = null;
            _data?.Dispose();
            _data = null;
            _companionSnapshot?.Dispose();
            _companionSnapshot = null;
            _snapshot?.Dispose();
            _snapshot = null;
            _companionSource = null;
            _disposed = true;
        }
        catch (Exception failure)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = this;
            throw;
        }
    }
}
