using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats;

/// <summary>
///     <see cref="AssetSource" /> backed by a single entry inside an archive.
///     Shares an <see cref="ArchiveAssetBackend" /> with every other entry from
///     the same archive, so the archive bytes are read once and entry lookups
///     are a cheap dictionary hit. Companion resolution uses a unique basename
///     match in the selected entry's directory, then falls back only when that
///     basename is unique across the archive; ambiguous matches are left
///     unresolved rather than chosen by archive order.
///     <see cref="AssetSource.FileSystemPath" /> is always null; callers that
///     truly need a path must degrade to byte-based APIs.
/// </summary>
public sealed class ArchiveAssetSource(ArchiveAssetBackend backend, ArchiveEntry entry) : AssetSource
{

    /// <summary>The archive this source reads from; exposed so consumers that need</summary>
    /// <summary>to enumerate all entries (e.g. skeleton scoring) can.</summary>
    public ArchiveAssetBackend Backend { get; } = backend;

    /// <summary>The specific entry this source represents within the archive.</summary>
    public ArchiveEntry Entry { get; } = entry;

    public override string DisplayName => $"{Backend.DisplayPath}::{Entry.FullName}";
    public override string EntryName => Entry.Name;

    public override byte[] ReadBytes()
    {
        return Backend.ReadEntryBytes(Entry);
    }

    /// <summary>Opens the original entry occurrence without resolving its potentially duplicated path.</summary>
    /// <param name="cancellationToken">Cancels opening; subsequent asynchronous reads accept their own token.</param>
    /// <returns>A caller-disposed cursor borrowing the retained archive owner.</returns>
    /// <remarks>Raw disk entries stream; existing compressed and non-file implementations may materialize bytes. Retain the source lease through stream disposal.</remarks>
    public override Stream OpenRead(CancellationToken cancellationToken = default)
        => Backend.FileSystem.OpenRead(Entry, cancellationToken);

    public override bool CompanionExists(string nameWithExtension)
    {
        return FindCompanionEntry(nameWithExtension) != null;
    }

    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        var companionEntry = FindCompanionEntry(nameWithExtension);
        return companionEntry == null ? null : Backend.ReadEntryBytes(companionEntry);
    }

    /// <inheritdoc />
    public override byte[]? TryReadRelativeCompanion(string relativePath)
    {
        var normalized = NormalizeRelativeCompanionPath(relativePath);
        if (normalized is null)
        {
            return null;
        }
        var directory = GetEntryDirectory(Entry);
        var wanted = directory.Length == 0 ? normalized : directory + "/" + normalized;
        var matches = Backend.FindAllByName(GetEntryBasename(normalized))
            .Where(candidate => candidate.FullName.Replace('\\', '/').Equals(wanted, StringComparison.OrdinalIgnoreCase))
            .Take(2).ToArray();
        return matches.Length == 1 ? Backend.ReadEntryBytes(matches[0]) : null;
    }

    public override byte[]? TryReadCompanion(
        string stem,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        // Subdirs are ignored — archive entries are treated as a flat namespace.
        foreach (var ext in extensions)
        {
            var bytes = TryReadCompanion(stem + ext);
            if (bytes != null)
            {
                return bytes;
            }
        }

        return null;
    }

    /// <summary>Opens the exact companion occurrence selected by the existing unique-basename rules.</summary>
    /// <param name="nameWithExtension">The original requested companion basename.</param>
    /// <param name="maximumBytes">Maximum decoded companion extent, checked before the backend may allocate/decode it.</param>
    /// <param name="cancellationToken">Cancels opening the caller-owned cursor.</param>
    /// <returns>A caller-disposed stream, or null for an absent or ambiguous companion.</returns>
    /// <remarks>The caller retains the existing archive lease through reads and stream disposal; the backend is never owned here.</remarks>
    public override Stream? TryOpenCompanion(string nameWithExtension, long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        cancellationToken.ThrowIfCancellationRequested();
        var companionEntry = FindCompanionEntry(nameWithExtension);
        if (companionEntry is null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        // Preserve the existing byte-companion admission before choosing its streaming cursor.
        if (companionEntry.Size > int.MaxValue)
        {
            throw new InvalidDataException(
                $"{Backend.DisplayPath}::{companionEntry.FullName}: entry size {companionEntry.Size} exceeds the 2 GB per-entry limit.");
        }
        if (companionEntry.Size > maximumBytes)
        {
            throw new NotSupportedException("Companion input exceeds the requested byte budget.");
        }
        return Backend.FileSystem.OpenRead(companionEntry, cancellationToken);
    }

    /// <summary>
    ///     Reads a companion only when exactly one matching basename belongs to
    ///     this entry's archive directory. Unlike <see cref="TryReadCompanion(string)" />,
    ///     this never uses the archive-wide unique-basename fallback.
    /// </summary>
    internal byte[]? TryReadSameDirectoryCompanion(string nameWithExtension)
    {
        var companionEntry = FindSameDirectoryCompanionEntry(
            GetEntryBasename(nameWithExtension),
            out _);
        return companionEntry == null ? null : Backend.ReadEntryBytes(companionEntry);
    }

    internal ArchiveAssetSource? OpenSameDirectoryCompanionSource(string name)
    {
        var candidate = FindSameDirectoryCompanionEntry(GetEntryBasename(name), out _);
        return candidate is null ? null : new ArchiveAssetSource(Backend, candidate);
    }

    /// <inheritdoc />
    /// <remarks>Lists the entries of this entry's own archive directory, as the archive trigger index does.</remarks>
    public override IReadOnlyList<string> ListCompanions(string suffix)
    {
        ArgumentException.ThrowIfNullOrEmpty(suffix);
        var directory = GetEntryDirectory(Entry);
        return OrderCompanionNames(Backend.Entries
            .Where(entry => GetEntryDirectory(entry).Equals(directory, StringComparison.OrdinalIgnoreCase))
            .Select(static entry => GetEntryBasename(entry.Name))
            .Where(name => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.Ordinal));
    }

    private ArchiveEntry? FindCompanionEntry(string nameWithExtension)
    {
        var basename = GetEntryBasename(nameWithExtension);
        var candidates = Backend.FindAllByName(basename);
        if (candidates.Count == 0)
        {
            return null;
        }

        // Archives such as THAW DATAP.WAD contain same-named male/female CAS
        // textures. The game resolves those relative to the model directory;
        // a flat first-wins lookup silently binds the other model's texture.
        var sameDirectory = FindSameDirectoryCompanionEntry(basename, out var foundInDirectory);
        if (foundInDirectory)
        {
            return sameDirectory;
        }

        // Preserve the legacy flat fallback only when archive-wide ownership
        // is unambiguous. Multiple remote matches have no safe first choice.
        return candidates.Count == 1 ? candidates[0] : null;
    }

    private ArchiveEntry? FindSameDirectoryCompanionEntry(
        string basename,
        out bool foundInDirectory)
    {
        foundInDirectory = false;
        var selectedDirectory = GetEntryDirectory(Entry);
        ArchiveEntry? sameDirectory = null;
        foreach (var candidate in Backend.FindAllByName(basename))
        {
            if (!string.Equals(
                    GetEntryDirectory(candidate),
                    selectedDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (foundInDirectory)
            {
                return null;
            }

            foundInDirectory = true;
            sameDirectory = candidate;
        }

        return sameDirectory;
    }

    private static string GetEntryDirectory(ArchiveEntry entry)
    {
        if (!string.IsNullOrEmpty(entry.Directory))
        {
            return entry.Directory.Replace('\\', '/').Trim('/');
        }

        var normalized = entry.Name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator].Trim('/');
    }

    private static string GetEntryBasename(string name)
    {
        var normalized = name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? normalized : normalized[(separator + 1)..];
    }
}
