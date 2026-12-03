using NeversoftMultitool.Core.Formats.Nds;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Operations;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Retains an archive and its exact selected companions through independently leased extraction jobs.</summary>
/// <remarks>
///     Shared owns reference counting and retryable stream retirement. This adapter only serializes cursor use;
///     PAK preparation retains its existing decoded wrapper once; CUT and NDS keep one bounded private snapshot after
///     retiring its original source. No reader borrows another browser's source.
///     Callers retain failed disposal for retry.
/// </remarks>
internal sealed class RetainedArchiveInput : IAsyncDisposable
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> SnapshotRetirementStages =
        [[StreamingMediaProcess.RetirementDataKey]];
    private static readonly IReadOnlyList<IReadOnlyList<string>> JarRetirementStages =
        [[StagedStreamExport.OutputRetirementDataKey], [StreamingMediaProcess.RetirementDataKey],
            ["SeekableInputSnapshot.InputRetirement"]];
    private static readonly IReadOnlyList<IReadOnlyList<string>> ZodiacRetirementStages =
        [[StagedStreamExport.OutputRetirementDataKey], [StagedStreamExport.InputRetirementDataKey],
            [StreamingMediaProcess.RetirementDataKey],
            ["SeekableInputSnapshot.InputRetirement"]];
    private const string JarSourceFailureKey = "RetainedArchiveInput.JarSourceFailure";
    private static readonly IReadOnlyList<string> JarPreparationKeys = [JarSourceFailureKey];
    private readonly Stream _source;
    private readonly MediaInputOwner _owner;
    private readonly Lock _admission = new();
    private readonly SemaphoreSlim _cursor = new(1, 1);
    private readonly RetainedArchiveCompanion[] _companions;
    private readonly PakArchivePreparation? _pakPreparation;
    private readonly JamdatArchivePreparation? _jamdatPreparation;
    private readonly ArchiveSnapshotPreparation? _snapshotPreparation;
    private readonly HashSet<IAsyncDisposable> _pendingOwners = new(ReferenceEqualityComparer.Instance);
    private MediaInputOwner? _pendingRetirement;
    private IReadOnlyList<(string Path, Stream Source)>? _companionSources;
    private IReadOnlyList<ArchiveEntry>? _entries;
    private bool _pakCompanionDiscoveryPending;
    // The selected slot belongs to _owner along with the other retained resources.
    private int _pakCompanionIndex;
    private bool _closing;

    /// <summary>Takes the readable, seekable stream after validating its naming path and capabilities.</summary>
    /// <param name="source">Owned only when construction succeeds; never reopened by path.</param>
    /// <param name="inputPath">Original naming and diagnostic path, independent of cursor ownership.</param>
    /// <param name="format">One of the supported ZIP, JAR, plain/compressed PRE, PKR, BON, DDX, DTRZ, J2ME, JAMDAT, CUT, NDS, Zodiac, WAD or PAK readers.</param>
    /// <param name="companions">Required ordered WAD indexes or PAK companion candidates.</param>
    /// <param name="openJamdatCompanion">Optional original JAMDAT companion opener; captured holders never reopen a successful acquisition.</param>
    internal RetainedArchiveInput(Stream source, string inputPath, ArchiveExtractionFormat format,
        IReadOnlyList<RetainedArchiveCompanion>? companions = null, Func<string, Stream>? openJamdatCompanion = null)
        : this(source, inputPath, format, companions, false, openJamdatCompanion)
    {
    }

    /// <summary>Captures all retirement resources before any listing or deferred companion discovery runs.</summary>
    /// <param name="source">The original readable, seekable archive stream.</param>
    /// <param name="inputPath">The original naming path.</param>
    /// <param name="format">The selected supported archive reader.</param>
    /// <param name="companions">The exact selected companions, or the factory's unopened PAK candidate.</param>
    /// <param name="discoverPakCompanion">Whether listing must first apply the existing physical PAB length policy.</param>
    /// <param name="openJamdatCompanion">The optional opener used only for original JAMDAT companion acquisition.</param>
    private RetainedArchiveInput(Stream source, string inputPath, ArchiveExtractionFormat format,
        IReadOnlyList<RetainedArchiveCompanion>? companions, bool discoverPakCompanion, Func<string, Stream>? openJamdatCompanion)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(inputPath);
        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException("Archive input must be readable and seekable.", nameof(source));
        }
        if (format is not (ArchiveExtractionFormat.Zip or ArchiveExtractionFormat.Jar or ArchiveExtractionFormat.Pre or ArchiveExtractionFormat.CompressedPre or
            ArchiveExtractionFormat.Pkr or ArchiveExtractionFormat.Bon or ArchiveExtractionFormat.Zodiac or ArchiveExtractionFormat.Wad or
            ArchiveExtractionFormat.Pak or ArchiveExtractionFormat.Ddx or ArchiveExtractionFormat.Dtrz or
            ArchiveExtractionFormat.J2meResource or ArchiveExtractionFormat.Jamdat or ArchiveExtractionFormat.Cut or ArchiveExtractionFormat.Nds))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "This archive reader requires a different input adapter.");
        }
        if (openJamdatCompanion is not null && format != ArchiveExtractionFormat.Jamdat)
        {
            throw new ArgumentException("Only retained JAMDAT inputs accept a numeric companion opener.", nameof(openJamdatCompanion));
        }
        if (format == ArchiveExtractionFormat.Wad)
        {
            if (companions is null || companions.Count == 0)
            {
                throw new ArgumentException("A retained WAD requires its selected HED companions.", nameof(companions));
            }
        }
        else if (format == ArchiveExtractionFormat.Pak)
        {
            if (!discoverPakCompanion && companions is { Count: > 1 })
            {
                throw new ArgumentException("A retained PAK accepts only its selected PAB or MPK companion.", nameof(companions));
            }
        }
        else if (companions is not null)
        {
            throw new ArgumentException("This archive reader does not accept companions.", nameof(companions));
        }
        _companions = companions is null ? [] : [.. companions];
        var holders = new HashSet<RetainedArchiveCompanion>(ReferenceEqualityComparer.Instance);
        var sources = new HashSet<Stream>(ReferenceEqualityComparer.Instance) { source };
        var preparationCount = format is ArchiveExtractionFormat.Pak or ArchiveExtractionFormat.Jamdat ? 1 : 0;
        var resources = new IAsyncDisposable[_companions.Length + preparationCount + 1];
        for (var index = 0; index < _companions.Length; index++)
        {
            var companion = _companions[index];
            ArgumentNullException.ThrowIfNull(companion);
            companion.ValidateForTransfer();
            if (!holders.Add(companion) || companion.OpenedSource is { } opened && !sources.Add(opened))
            {
                throw new ArgumentException("Archive resources cannot transfer the same holder or stream twice.", nameof(companions));
            }
            resources[index + preparationCount] = companion;
        }
        if (format == ArchiveExtractionFormat.Pak)
        {
            // Construct without I/O so every resource is owned before wrapper decoding can fail.
            _pakPreparation = new PakArchivePreparation(source, inputPath);
            resources[0] = _pakPreparation;
        }
        if (format == ArchiveExtractionFormat.Jamdat)
        {
            // Own the future companion holder before its first directory discovery or stream open.
            _jamdatPreparation = new JamdatArchivePreparation(source, inputPath, openJamdatCompanion);
            resources[0] = _jamdatPreparation;
        }
        if (format is ArchiveExtractionFormat.Cut or ArchiveExtractionFormat.Nds)
        {
            // This holder exclusively owns both the original source and its future temporary capture.
            _snapshotPreparation = new ArchiveSnapshotPreparation(source, format == ArchiveExtractionFormat.Cut ? "CUT" : "NDS");
            resources[^1] = _snapshotPreparation;
        }
        else
        {
            resources[^1] = source;
        }
        CompanionPaths = discoverPakCompanion
            ? Array.Empty<string>()
            : Array.AsReadOnly(_companions.Select(companion => companion.Path).ToArray());
        _pakCompanionDiscoveryPending = discoverPakCompanion;
        _pakCompanionIndex = format == ArchiveExtractionFormat.Pak && !discoverPakCompanion && _companions.Length > 0
            ? 0 : -1;
        _owner = new MediaInputOwner(resources);
        _source = source;
        InputPath = inputPath;
        Format = format;
    }

    /// <summary>Opens the primary and owns lazy companion holders before any companion listing can fail.</summary>
    /// <param name="path">The original physical archive and naming path.</param>
    /// <param name="format">The selected reader; WAD and PAK retain their established companion selection.</param>
    /// <param name="cancellationToken">Cancels discovery and primary admission; listing later controls companion opening.</param>
    /// <returns>The root responsible for the primary and lazy companions, ready for TryLoadListing.</returns>
    /// <remarks>
    ///     WAD discovery precedes primary opening. PAK discovery is deferred until listing, after its primary-only
    ///     probe, preserving the caller's probe/error boundary. CUT and NDS snapshot its complete original source and
    ///     closes its handle before publishing a listing or writing outputs, preserving Windows alias replacement.
    ///     Callers retain the root even if listing fails.
    /// </remarks>
    internal static RetainedArchiveInput Open(string path, ArchiveExtractionFormat format,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (format is not (ArchiveExtractionFormat.Zip or ArchiveExtractionFormat.Jar or ArchiveExtractionFormat.Pre or ArchiveExtractionFormat.CompressedPre or
            ArchiveExtractionFormat.Pkr or ArchiveExtractionFormat.Bon or ArchiveExtractionFormat.Zodiac or ArchiveExtractionFormat.Wad or
            ArchiveExtractionFormat.Pak or ArchiveExtractionFormat.Ddx or ArchiveExtractionFormat.Dtrz or
            ArchiveExtractionFormat.J2meResource or ArchiveExtractionFormat.Jamdat or ArchiveExtractionFormat.Cut or ArchiveExtractionFormat.Nds))
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "This archive reader requires a different input adapter.");
        }
        RetainedArchiveCompanion[]? companions = null;
        if (format == ArchiveExtractionFormat.Wad)
        {
            companions = WadArchive.GetHedPaths(path, cancellationToken)
                .Select(hedPath => new RetainedArchiveCompanion(hedPath)).ToArray();
        }
        else if (format == ArchiveExtractionFormat.Pak)
        {
            companions = PakArchive.GetCompanionCandidates(path)
                .Select(static candidate => new RetainedArchiveCompanion(candidate)).ToArray();
        }
        cancellationToken.ThrowIfCancellationRequested();
        var source = File.OpenRead(path);
        try
        {
            return new RetainedArchiveInput(source, path, format, companions, format == ArchiveExtractionFormat.Pak, null);
        }
        catch (Exception constructionFailure)
        {
            try
            {
                source.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(constructionFailure, cleanupFailure);
            }
            throw;
        }
    }

    /// <summary>The original path used only for output naming and source diagnostics.</summary>
    internal string InputPath { get; }

    /// <summary>The admitted reader; other specialized routes retain their existing adapters.</summary>
    internal ArchiveExtractionFormat Format { get; }

    /// <summary>The captured companion paths; PAK publishes its optional selection only after primary admission.</summary>
    internal IReadOnlyList<string> CompanionPaths { get; private set; }

    /// <summary>The existing machine format label used by the independent archive pane.</summary>
    internal string FormatLabel => Format switch
    {
        ArchiveExtractionFormat.Zip => "ZIP",
        ArchiveExtractionFormat.Jar => "JAR",
        ArchiveExtractionFormat.Pre => "PRE",
        ArchiveExtractionFormat.CompressedPre => "PRE3",
        ArchiveExtractionFormat.Pkr => "PKR3",
        ArchiveExtractionFormat.Bon => "BON",
        ArchiveExtractionFormat.Wad => "WAD",
        ArchiveExtractionFormat.Pak => "PAK",
        ArchiveExtractionFormat.Ddx => "DDX",
        ArchiveExtractionFormat.Dtrz => "DTRZ",
        ArchiveExtractionFormat.J2meResource => "J2ME Resources",
        ArchiveExtractionFormat.Jamdat => "JAMDAT",
        ArchiveExtractionFormat.Cut => "CUT",
        ArchiveExtractionFormat.Nds => "NDS",
        ArchiveExtractionFormat.Zodiac => "Zodiac DAT",
        _ => throw new InvalidOperationException("Unsupported retained archive reader.")
    };

    /// <summary>The original ordered listing; callers must not mutate its entry descriptors.</summary>
    internal IReadOnlyList<ArchiveEntry> Entries => Volatile.Read(ref _entries) ??
        throw new InvalidOperationException("The retained archive has no complete listing.");

    /// <summary>Probes only the original PAK primary and retains its prepared wrapper for subsequent listing.</summary>
    /// <param name="token">Cancels cursor admission and publication; existing wrapper decoding is synchronous.</param>
    /// <returns>Whether the primary contains a recognized PAK table, without opening its companion.</returns>
    /// <remarks>Probe failures propagate so callers can preserve their existing raw-data/error presentation boundary.</remarks>
    internal bool TryIsPakArchive(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);
        if (Format != ArchiveExtractionFormat.Pak)
        {
            throw new InvalidOperationException("Only retained PAK inputs support the PAK table probe.");
        }
        _cursor.Wait(token);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);
            var recognized = PakArchive.IsPakArchive(PreparePak());
            token.ThrowIfCancellationRequested();
            return recognized;
        }
        finally { _cursor.Release(); }
    }

    /// <summary>Runs RAW's original filename/index probe without reading resource prefixes or publishing a listing.</summary>
    /// <param name="token">Cancels cursor admission and probe completion; the CLI deliberately supplies None.</param>
    /// <returns>Whether the captured original has the existing resource filename and valid bounded index.</returns>
    internal bool TryIsJ2meResourceArchive(CancellationToken token = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);
        if (Format != ArchiveExtractionFormat.J2meResource)
        {
            throw new InvalidOperationException("Only retained J2ME resources support the resource index probe.");
        }
        _cursor.Wait(token);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);
            var recognized = J2MeResourceArchive.IsResourceFileName(InputPath) && J2MeResourceArchive.IsArchive(_source);
            token.ThrowIfCancellationRequested();
            return recognized;
        }
        catch (Exception failure)
        {
            RetainSnapshotPrerequisites(failure);
            throw;
        }
        finally { _cursor.Release(); }
    }

    /// <summary>Probes and lists the same retained cursor before making extraction leases available.</summary>
    /// <param name="token">Cancels admission, bounded CUT/NDS snapshot capture and publication around each existing synchronous grammar.</param>
    /// <returns>False for non-ZIP magic, recognized compressed PRE, raw PAK data or ordinary Zodiac probe refusal; other malformed listings throw.</returns>
    internal bool TryLoadListing(CancellationToken token)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);
        _cursor.Wait(token);
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _closing), this);
            if (_entries is not null)
            {
                return true;
            }
            if (Format == ArchiveExtractionFormat.Zip && !QZipArchive.IsZip(_source))
            {
                return false;
            }
            if (Format == ArchiveExtractionFormat.Pre && CompressedPreArchive.IsCompressedPre(_source))
            {
                return false;
            }
            if (Format == ArchiveExtractionFormat.Pak)
            {
                if (!PakArchive.IsPakArchive(PreparePak()))
                {
                    return false;
                }
                CapturePakCompanion();
            }
            if (Format == ArchiveExtractionFormat.J2meResource &&
                (!J2MeResourceArchive.IsResourceFileName(InputPath) || !J2MeResourceArchive.IsArchive(_source)))
            {
                return false;
            }
            if (Format == ArchiveExtractionFormat.Jamdat && !JamdatArchive.IsFirstChunk(InputPath))
            {
                return false;
            }
            var entries = Format switch
            {
                ArchiveExtractionFormat.Zip => QZipArchive.GetFileList(_source),
                ArchiveExtractionFormat.Jar => JarArchive.GetFileList(_source, token),
                ArchiveExtractionFormat.Pre => PreArchive.GetFileList(_source),
                ArchiveExtractionFormat.CompressedPre => CompressedPreArchive.GetFileList(_source),
                ArchiveExtractionFormat.Pkr => PkrArchive.GetFileList(_source),
                ArchiveExtractionFormat.Bon => BonArchive.GetFileList(_source),
                ArchiveExtractionFormat.Ddx => DdxArchive.GetFileList(_source),
                ArchiveExtractionFormat.Dtrz => DtrzArchive.GetFileList(_source),
                ArchiveExtractionFormat.J2meResource => J2MeResourceArchive.GetFileList(_source),
                ArchiveExtractionFormat.Jamdat => JamdatArchive.GetFileList(PrepareJamdat(token), token),
                ArchiveExtractionFormat.Cut => CutArchive.GetFileList(PrepareSnapshot(token), InputPath),
                ArchiveExtractionFormat.Nds => NdsRomArchive.GetFileList(PrepareSnapshot(token)),
                ArchiveExtractionFormat.Zodiac => ZodiacArchive.GetFileList(_source),
                ArchiveExtractionFormat.Wad => WadArchive.GetFileList(_source, InputPath, OpenCompanions(token), token),
                ArchiveExtractionFormat.Pak => PakArchive.GetFileList(PreparePak(), _pakCompanionIndex >= 0),
                _ => throw new InvalidOperationException("Unsupported retained archive reader.")
            };
            token.ThrowIfCancellationRequested();
            Volatile.Write(ref _entries, entries.AsReadOnly());
            return true;
        }
        catch (Exception failure) when (Format == ArchiveExtractionFormat.Zodiac && IsUnrecognizedZodiacFailure(failure))
        {
            return false;
        }
        catch (Exception failure) when (Format is ArchiveExtractionFormat.Cut or ArchiveExtractionFormat.Nds or
            ArchiveExtractionFormat.Jar or ArchiveExtractionFormat.Dtrz or ArchiveExtractionFormat.J2meResource or ArchiveExtractionFormat.Jamdat or ArchiveExtractionFormat.Zodiac)
        {
            RetainSnapshotPrerequisites(failure);
            throw;
        }
        finally { _cursor.Release(); }
    }

    /// <summary>Preserves Zodiac's old non-archive probe disposition without normalizing cancellation or declared owners.</summary>
    /// <param name="failure">The completed probe or opening failure whose exact cleanup markers have been published.</param>
    /// <returns>True only for an ordinary former IsArchive refusal with no retained prerequisite.</returns>
    internal static bool IsUnrecognizedZodiacFailure(Exception failure) =>
        (failure is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) &&
        AssetInputRetirement.GetRetirement(failure, "RetainedArchiveInput.ZodiacRetirement", ZodiacRetirementStages, []) is null;

    /// <summary>Preserves DTRZ's old non-archive probe disposition without discarding declared cleanup owners.</summary>
    /// <param name="failure">The original opening or listing failure with its existing retirement data intact.</param>
    /// <returns>True only for an ordinary former IsArchive refusal with no retained prerequisite.</returns>
    internal static bool IsUnrecognizedDtrzFailure(Exception failure) =>
        (failure is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) &&
        AssetInputRetirement.GetRetirement(failure, "RetainedArchiveInput.DtrzRetirement", SnapshotRetirementStages, []) is null;

    /// <summary>Preserves the exact old JAR probe catch set while keeping declared cleanup failures owned.</summary>
    /// <param name="failure">The unchanged opening or complete-listing failure.</param>
    /// <returns>True only for an unmarked old IsJar refusal; UnauthorizedAccessException still propagates.</returns>
    internal static bool IsUnrecognizedJarFailure(Exception failure) =>
        (failure is IOException or InvalidDataException or ArgumentException or NotSupportedException) &&
        AssetInputRetirement.GetRetirement(failure, "RetainedArchiveInput.JarRetirement", JarRetirementStages, JarPreparationKeys) is null;

    /// <summary>Preserves ordinary JAMDAT probe refusal without discarding its output or companion cleanup.</summary>
    /// <param name="failure">The unchanged opening, companion or listing failure.</param>
    /// <returns>True only for an ordinary former IsArchive refusal without a pending owner.</returns>
    internal static bool IsUnrecognizedJamdatFailure(Exception failure) =>
        (failure is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) &&
        AssetInputRetirement.GetRetirement(failure, "RetainedArchiveInput.JamdatRetirement", SnapshotRetirementStages, []) is null;

    /// <summary>Captures job ownership before queueing work or replacing the selected input.</summary>
    /// <returns>A child that may finish using the cursor after this root closes admission.</returns>
    internal RetainedArchiveExtractionLease AcquireExtractionLease()
    {
        // Reference admission never waits for extraction I/O or callbacks on the mutable cursor.
        lock (_admission)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            _ = Entries;
            return new RetainedArchiveExtractionLease(this, _owner.AcquireLease());
        }
    }

    /// <summary>Closes new job admission and relinquishes the root after active cursor users finish.</summary>
    /// <returns>Actual retirement when no child remains; failed retirement is retried by the same reference.</returns>
    public async ValueTask DisposeAsync()
    {
        lock (_admission)
        {
            Volatile.Write(ref _closing, true);
        }
        await _cursor.WaitAsync().ConfigureAwait(false);
        try
        {
            await RetirePendingAsync().ConfigureAwait(false);
            await _owner.DisposeAsync().ConfigureAwait(false);
        }
        finally { _cursor.Release(); }
    }

    /// <summary>Uses the borrowed job's original stream with exclusive access through the final callback.</summary>
    /// <param name="job">The child whose admission is checked after waiting for the cursor.</param>
    /// <param name="outputDirectory">The existing extraction destination.</param>
    /// <param name="progress">The original entry-completion callback, held inside cursor ownership.</param>
    /// <param name="token">Cancels waiting, CUT/NDS snapshot admission and existing entry-boundary work.</param>
    internal void Extract(RetainedArchiveExtractionLease job, string outputDirectory, Action<int, int>? progress,
        CancellationToken token)
    {
        _cursor.Wait(token);
        try
        {
            job.ThrowIfClosing();
            switch (Format)
            {
                case ArchiveExtractionFormat.Zip: QZipArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Jar: JarArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Pre: PreArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.CompressedPre: CompressedPreArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Pkr: PkrArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Bon: BonArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Ddx: DdxArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Dtrz: DtrzArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.J2meResource: J2MeResourceArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Jamdat: JamdatArchive.ExtractFiles(PrepareJamdat(token), outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Cut: CutArchive.ExtractFiles(PrepareSnapshot(token), InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Nds: NdsRomArchive.ExtractFiles(PrepareSnapshot(token), outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Zodiac: ZodiacArchive.ExtractFiles(_source, InputPath, outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Wad: WadArchive.ExtractFiles(_source, InputPath, OpenCompanions(token), outputDirectory, progress, token); break;
                case ArchiveExtractionFormat.Pak:
                    token.ThrowIfCancellationRequested();
                    if (Entries.Count != 0)
                    {
                        var companion = _pakCompanionIndex >= 0 ? _companions[_pakCompanionIndex].Open(token) : null;
                        PakArchive.ExtractFiles(PreparePak(), companion, outputDirectory, progress, token);
                    }
                    break;
                default: throw new InvalidOperationException("Unsupported retained archive reader.");
            }
        }
        catch (Exception failure) when (Format is ArchiveExtractionFormat.Cut or ArchiveExtractionFormat.Nds or
            ArchiveExtractionFormat.Jar or ArchiveExtractionFormat.Dtrz or ArchiveExtractionFormat.J2meResource or ArchiveExtractionFormat.Jamdat or ArchiveExtractionFormat.Zodiac)
        {
            RetainSnapshotPrerequisites(failure);
            throw;
        }
        finally { _cursor.Release(); }
    }

    /// <summary>Retains declared snapshot, reader and Zodiac output prerequisites ahead of the source and every lease release.</summary>
    /// <param name="failure">The unchanged completed failure carrying existing Shared retirement markers.</param>
    /// <remarks>Called only under cursor exclusion. Lookup does not dispose or retry any resource; the same cached
    /// projection is admitted once and existing Shared owners retain all retry and completed-stage state.
    /// JAR's standard ZIP metadata wrapper links its original source failure through a declared preparation key;
    /// the wrapper and its original cause remain intact.</remarks>
    private void RetainSnapshotPrerequisites(Exception failure)
    {
        var cacheKey = Format switch
        {
            ArchiveExtractionFormat.Cut => "RetainedArchiveInput.CutRetirement",
            ArchiveExtractionFormat.Nds => "RetainedArchiveInput.NdsRetirement",
            ArchiveExtractionFormat.Jar => "RetainedArchiveInput.JarRetirement",
            ArchiveExtractionFormat.Dtrz => "RetainedArchiveInput.DtrzRetirement",
            ArchiveExtractionFormat.J2meResource => "RetainedArchiveInput.J2meResourceRetirement",
            ArchiveExtractionFormat.Jamdat => "RetainedArchiveInput.JamdatRetirement",
            ArchiveExtractionFormat.Zodiac => "RetainedArchiveInput.ZodiacRetirement",
            _ => throw new InvalidOperationException("This retained reader has no snapshot retirement route.")
        };
        if (Format == ArchiveExtractionFormat.Jar && failure is InvalidDataException { InnerException: { } sourceFailure })
        {
            failure.Data[JarSourceFailureKey] = sourceFailure;
        }
        var stages = SnapshotRetirementStages;
        if (Format == ArchiveExtractionFormat.Jar)
        {
            stages = JarRetirementStages;
        }
        else if (Format == ArchiveExtractionFormat.Zodiac)
        {
            stages = ZodiacRetirementStages;
        }
        var pending = AssetInputRetirement.GetRetirement(failure, cacheKey, stages,
            Format == ArchiveExtractionFormat.Jar ? JarPreparationKeys : []);
        if (pending is null || !_pendingOwners.Add(pending))
        {
            return;
        }
        _pendingRetirement = _pendingRetirement is null
            ? new MediaInputOwner(pending)
            : new MediaInputOwner(_pendingRetirement, pending);
    }

    /// <summary>Drains existing pending output owners before releasing any original source reference.</summary>
    /// <returns>The fresh ordered retirement attempt; a failure leaves its owner available for an explicit retry.</returns>
    /// <remarks>Called only under cursor exclusion. Source and lease retirement cannot run until this completes.</remarks>
    private async ValueTask RetirePendingAsync()
    {
        if (_pendingRetirement is not { } pending)
        {
            return;
        }
        await pending.DisposeAsync().ConfigureAwait(false);
        _pendingRetirement = null;
        _pendingOwners.Clear();
    }

    /// <summary>Captures the complete archive and closes its original handle once under the existing cursor exclusion.</summary>
    /// <param name="token">Cancels this admission without attaching cancellation to the completed snapshot or its leases.</param>
    /// <returns>The same owning holder used by listing, extraction and final retirement.</returns>
    private ArchiveSnapshotPreparation PrepareSnapshot(CancellationToken token)
    {
        var preparation = _snapshotPreparation ??
            throw new InvalidOperationException("The retained archive has no snapshot preparation.");
        preparation.Initialize(token);
        return preparation;
    }

    /// <summary>Initializes the already owned PAK holder once while its caller holds cursor exclusion.</summary>
    /// <returns>The original prepared primary; partial preparation remains owned if initialization throws.</returns>
    private PakArchivePreparation PreparePak()
    {
        var preparation = _pakPreparation ??
            throw new InvalidOperationException("The retained archive has no PAK preparation.");
        if (!preparation.IsInitialized)
        {
            preparation.Initialize();
        }
        return preparation;
    }

    /// <summary>Captures optional PAB/MPK presence once without opening or decoding the companion.</summary>
    /// <remarks>Candidate holders are already owned, including when metadata discovery throws.</remarks>
    private void CapturePakCompanion()
    {
        if (!_pakCompanionDiscoveryPending)
        {
            return;
        }
        _pakCompanionIndex = Array.FindIndex(_companions, static candidate => PakArchive.HasCompanionData(candidate.Path));
        CompanionPaths = _pakCompanionIndex >= 0
            ? Array.AsReadOnly(new[] { _companions[_pakCompanionIndex].Path }) : Array.Empty<string>();
        _pakCompanionDiscoveryPending = false;
    }

    /// <summary>Reuses the exact original numeric chunks under the existing serialized cursor ownership.</summary>
    /// <param name="token">Cancels companion acquisition and publication at the existing ownership boundaries.</param>
    /// <returns>The borrowed original streams for bounded table reads and member copies, without a joined array.</returns>
    private IReadOnlyList<Stream> PrepareJamdat(CancellationToken token)
    {
        var preparation = _jamdatPreparation ?? throw new InvalidOperationException("No JAMDAT preparation was admitted.");
        var chunks = preparation.GetChunks(token);
        CompanionPaths = preparation.CompanionPaths;
        return chunks;
    }

    /// <summary>Opens each original companion under cursor exclusion and reuses that exact set for extraction.</summary>
    /// <param name="token">Cancels each admission without losing streams already captured by their holders.</param>
    /// <returns>The immutable original path/stream pairs; partially opened sets remain held for retry or retirement.</returns>
    private IReadOnlyList<(string Path, Stream Source)> OpenCompanions(CancellationToken token)
    {
        if (_companionSources is not null)
        {
            return _companionSources;
        }
        var sources = new (string Path, Stream Source)[_companions.Length];
        for (var index = 0; index < _companions.Length; index++)
        {
            var companion = _companions[index];
            sources[index] = (companion.Path, companion.Open(token));
        }
        _companionSources = Array.AsReadOnly(sources);
        return _companionSources;
    }

    /// <summary>Retires a child's Shared reference after active stream access and callbacks have drained.</summary>
    /// <param name="lease">The responsible reference, retained by its caller on retirement failure.</param>
    /// <returns>The complete retirement attempt, including final underlying stream closure when applicable.</returns>
    internal async ValueTask ReleaseLeaseAsync(MediaInputLease lease)
    {
        await _cursor.WaitAsync().ConfigureAwait(false);
        try
        {
            await RetirePendingAsync().ConfigureAwait(false);
            await lease.DisposeAsync().ConfigureAwait(false);
        }
        finally { _cursor.Release(); }
    }
}
