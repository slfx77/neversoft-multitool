using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gob;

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
    private int _disposeState;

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
    {
        if (NestingDepth >= ArchiveFileSystem.MaxNestingDepth)
        {
            return null;
        }

        var ext = ArchiveTypeDetector.GetArchiveExtension(entry.Name);
        if (!ArchiveTypeDetector.CanNest(entry.Name))
        {
            return null;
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
        // SAME parent (THAW DATAP.WAD holds anims.pak.ps2 + anims.pab.ps2), and a
        // nested GOB always does — the DS carts' Nitro tree holds main.gob beside
        // main.gfc, and the blob is unreadable without that index.
        byte[]? companion = null;
        Func<byte[]>? reloadCompanion = null;
        var companionName = ext switch
        {
            ".pak" or ".apk" => Path.GetFileName(PakArchive.GetPabPath(entry.Name)),
            ".gob" => Path.GetFileName(GobArchive.GetIndexPath(entry.Name)),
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

    public virtual void Dispose()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        Dispose(true);
        GC.SuppressFinalize(this);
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
