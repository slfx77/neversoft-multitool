using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     Shared entry-index and nested-open plumbing for the archive filesystems.
///     Indexes build lazily (scans list thousands of entries but look up few)
///     and are case-insensitive with '\'-vs-'/' normalized on both sides.
/// </summary>
#pragma warning disable S3881 // Dispose stays virtual to preserve the public 1.x subclassing contract.
public abstract class ArchiveFileSystemBase : IArchiveFileSystem
{
    private readonly Lazy<Dictionary<string, List<ArchiveEntry>>> _allByName;
    private readonly Lazy<Dictionary<string, ArchiveEntry>> _byName;
    private readonly Lazy<Dictionary<string, ArchiveEntry>> _byPath;
    private readonly Lock _disposeGate = new();
    private Task? _disposeTask;
    private int _disposeThreadId;

    protected ArchiveFileSystemBase(
        string displayPath, string containerPath, ArchiveAssetType type, int nestingDepth,
        IReadOnlyList<ArchiveEntry> entries, IArchiveFileSystem? parent)
    {
        DisplayPath = displayPath;
        ContainerPath = containerPath;
        Type = type;
        NestingDepth = nestingDepth;
        Entries = entries;
        Parent = parent;
        _byPath = new Lazy<Dictionary<string, ArchiveEntry>>(BuildPathIndex);
        _byName = new Lazy<Dictionary<string, ArchiveEntry>>(BuildNameIndex);
        _allByName = new Lazy<Dictionary<string, List<ArchiveEntry>>>(BuildAllByNameIndex);
    }

    public string DisplayPath { get; }
    public string ContainerPath { get; }
    public ArchiveAssetType Type { get; }
    public int NestingDepth { get; }
    public IArchiveFileSystem? Parent { get; }
    public IReadOnlyList<ArchiveEntry> Entries { get; }

    public abstract byte[] ReadEntry(ArchiveEntry entry);

    /// <inheritdoc />
    public virtual Stream OpenRead(ArchiveEntry entry, CancellationToken cancellationToken = default)
        => ArchiveEntryDecoder.OpenDecodedStream(this, entry, cancellationToken);

    public ArchiveEntry? FindByPath(string relativePath)
    {
        return _byPath.Value.GetValueOrDefault(NormalizePath(relativePath));
    }

    public ArchiveEntry? FindByName(string basename)
    {
        return _byName.Value.GetValueOrDefault(basename);
    }

    public IReadOnlyList<ArchiveEntry> FindAllByName(string basename)
    {
        return _allByName.Value.TryGetValue(basename, out var list) ? list : [];
    }

    public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry)
        => TryOpenNested(entry, CancellationToken.None);

    /// <inheritdoc />
    public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (NestingDepth >= ArchiveFileSystem.MaxNestingDepth)
        {
            return null;
        }

        var ext = ArchiveTypeDetector.GetArchiveExtension(entry.Name);
        if (!ArchiveTypeDetector.CanNest(entry.Name))
        {
            return null;
        }

        if (ext == ".jar")
        {
            try
            {
                return JarArchiveFileSystem.OpenNested(this, entry, cancellationToken);
            }
            catch (Exception failure) when (failure is InvalidDataException or IOException or ArgumentException
                                               or OverflowException or NotSupportedException
                && AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystemBase.NestedJarRetirement",
                    [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null)
            {
                return null;
            }
        }

        if (ext == ".gob")
        {
            try
            {
                return GobArchiveFileSystem.OpenNested(this, entry, cancellationToken);
            }
            catch (Exception failure) when (failure is InvalidDataException or IOException or ArgumentException
                                               or OverflowException
                && AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystemBase.NestedGobRetirement",
                    [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null)
            {
                return null;
            }
        }

        if (ext == ".pkr")
        {
            try
            {
                return CapturedArchiveFileSystem.OpenNested(this, entry, cancellationToken);
            }
            catch (Exception failure) when (failure is InvalidDataException or IOException or ArgumentException
                                               or OverflowException
                && AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystemBase.NestedPkrRetirement",
                    [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null)
            {
                return null;
            }
        }

        if (ext is ".pre" or ".prx" or ".prd" or ".prf" or ".prg")
        {
            try
            {
                return CapturedArchiveFileSystem.OpenNested(this, entry, cancellationToken);
            }
            catch (Exception failure) when (failure is InvalidDataException or IOException or ArgumentException
                                               or OverflowException
                && AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystemBase.NestedPreRetirement",
                    [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null)
            {
                return null;
            }
        }

        if (ext == ".sdat")
        {
            try
            {
                return CapturedArchiveFileSystem.OpenNested(this, entry, cancellationToken);
            }
            catch (Exception failure) when (failure is InvalidDataException or IOException or ArgumentException
                                               or OverflowException
                && AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystemBase.NestedSdatRetirement",
                    [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null)
            {
                return null;
            }
        }

        if (ext is ".raw" or ".dat" or ".dz" or ".0")
        {
            try
            {
                if (ext == ".0")
                    return this is JarArchiveFileSystem jar ? jar.OpenJamdat(entry, cancellationToken) : null;
                return CapturedArchiveFileSystem.OpenNested(this, entry, cancellationToken);
            }
            catch (Exception failure) when ((failure is InvalidDataException or IOException or ArgumentException or OverflowException ||
                                             (ext == ".0" && failure is NotSupportedException))
                && AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystemBase.NestedMobileRetirement",
                    [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null)
            {
                return null;
            }
        }

        if (ext is ".pak" or ".apk")
        {
            try
            {
                var captured = CapturedArchiveFileSystem.TryOpenNestedPak(this, entry, cancellationToken);
                if (captured is not null)
                {
                    return captured;
                }
            }
            catch (Exception failure) when (failure is InvalidDataException or IOException or ArgumentException
                                               or OverflowException
                && AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystemBase.NestedPakRetirement",
                    [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]], []) is null)
            {
                return null;
            }
        }

        byte[] data;
        try
        {
            data = ReadEntry(entry);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or EndOfStreamException
                                       or ArgumentException or OverflowException)
        {
            return null;
        }

        // Nested PAKs may ship their companion data as a sibling entry in the
        // SAME parent (THAW DATAP.WAD holds anims.pak.ps2 + anims.pab.ps2).
        byte[]? companion = null;
        Func<byte[]>? reloadCompanion = null;
        var companionName = ext switch
        {
            ".pak" or ".apk" => Path.GetFileName(PakArchive.GetPabPath(entry.Name)),
            _ => null
        };

        if (companionName != null)
        {
            var companionEntry = FindByPath(
                string.IsNullOrEmpty(entry.Directory) ? companionName : $"{entry.Directory}/{companionName}");
            if (companionEntry is { Size: > 32 })
            {
                try
                {
                    companion = ReadEntry(companionEntry);
                    reloadCompanion = () => ReadEntry(companionEntry);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or EndOfStreamException
                                               or ArgumentException or OverflowException)
                {
                    companion = null;
                }
            }
        }

        return ArchiveFileSystem.TryOpenNested(
            data, entry.Name, $"{DisplayPath}::{entry.FullName}", ContainerPath, NestingDepth + 1,
            this, () => ReadEntry(entry), companion, reloadCompanion);
    }

    /// <summary>Serializes resource cleanup and permits a later explicit retry when an attempt throws.</summary>
    /// <remarks>Overlapping callers observe the same attempt. Successful cleanup is final; synchronous reentry is rejected instead of waiting on itself. Subclasses must tolerate retry after partial cleanup.</remarks>
    /// <exception cref="InvalidOperationException">The current cleanup callback reenters this instance's disposal.</exception>
    public virtual void Dispose()
    {
        TaskCompletionSource? attempt = null;
        Task pending;
        lock (_disposeGate)
        {
            if (_disposeTask is { IsCompleted: false })
            {
                if (_disposeThreadId == Environment.CurrentManagedThreadId)
                {
#pragma warning disable S3877 // Reentry must fail before self-wait; returning would falsely report completed cleanup.
                    throw new InvalidOperationException("Archive cleanup cannot reenter itself.");
#pragma warning restore S3877
                }

                pending = _disposeTask;
            }
            else if (_disposeTask is { IsCompletedSuccessfully: true })
            {
                return;
            }
            else
            {
                attempt = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                pending = attempt.Task;
                _disposeTask = pending;
                _disposeThreadId = Environment.CurrentManagedThreadId;
            }
        }

        if (attempt is not null)
        {
            try
            {
                Dispose(true);
                GC.SuppressFinalize(this);
                lock (_disposeGate)
                {
                    _disposeThreadId = 0;
                    attempt.SetResult();
                }
            }
            catch (Exception exception)
            {
                lock (_disposeGate)
                {
                    _disposeThreadId = 0;
                    attempt.SetException(exception);
                }
            }
        }

        pending.GetAwaiter().GetResult();
    }

    /// <summary>Retains the existing integer-length range check for archive subclasses.</summary>
    /// <param name="position">The proposed start offset.</param>
    /// <param name="size">The proposed byte length.</param>
    /// <param name="sourceLength">The available container length.</param>
    /// <returns>True when the nonnegative range is entirely inside the container.</returns>
    protected static bool IsRangeWithin(long position, int size, long sourceLength)
        => IsRangeWithin(position, (long)size, sourceLength);

    /// <summary>Checks a byte range without overflowing its end offset.</summary>
    /// <param name="position">The proposed start offset.</param>
    /// <param name="size">The proposed byte length.</param>
    /// <param name="sourceLength">The available container length.</param>
    /// <returns>True when the nonnegative range is entirely inside the container.</returns>
    protected static bool IsRangeWithin(long position, long size, long sourceLength)
    {
        return position >= 0
               && size >= 0
               && position <= sourceLength
               && size <= sourceLength - position;
    }

    protected virtual void Dispose(bool disposing)
    {
    }

    private static string NormalizePath(string path)
    {
        return path.Replace('\\', '/').TrimStart('/');
    }

    private Dictionary<string, ArchiveEntry> BuildPathIndex()
    {
        var index = new Dictionary<string, ArchiveEntry>(Entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries)
        {
            index.TryAdd(NormalizePath(entry.FullName), entry);
        }

        return index;
    }

    private Dictionary<string, ArchiveEntry> BuildNameIndex()
    {
        var index = new Dictionary<string, ArchiveEntry>(Entries.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries)
        {
            // If two entries share a basename (possible with directory prefixes),
            // the first one wins; consumers can use FindAllByName to disambiguate.
            index.TryAdd(entry.Name, entry);
        }

        return index;
    }

    private Dictionary<string, List<ArchiveEntry>> BuildAllByNameIndex()
    {
        var index = new Dictionary<string, List<ArchiveEntry>>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries)
        {
            if (!index.TryGetValue(entry.Name, out var list))
            {
                list = [];
                index[entry.Name] = list;
            }

            list.Add(entry);
        }

        return index;
    }
}
#pragma warning restore S3881
