using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>
///     AssetSource adapter over a single archive-filesystem entry. This uses the
///     complete ArchiveFileSystem type set rather than ArchiveAssetBackend's
///     intentionally narrower legacy tab filter.
/// </summary>
internal sealed class ScriptArchiveAssetSource(
    IArchiveFileSystem fileSystem,
    ArchiveEntry entry) : AssetSource
{
    internal IArchiveFileSystem FileSystem => fileSystem;

    public override string DisplayName => $"{fileSystem.DisplayPath}::{entry.FullName}";

    public override string EntryName => EntryBasename(entry.Name);

    public override byte[] ReadBytes()
    {
        return fileSystem.ReadEntry(entry);
    }

    /// <inheritdoc />
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        return fileSystem.OpenRead(entry, cancellationToken);
    }

    public override bool CompanionExists(string nameWithExtension)
    {
        return FindCompanionEntry(nameWithExtension) != null;
    }

    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        var companion = FindCompanionEntry(nameWithExtension);
        return companion == null ? null : fileSystem.ReadEntry(companion);
    }

    public override byte[]? TryReadCompanion(
        string stem,
        IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        foreach (var extension in extensions)
        {
            var bytes = TryReadCompanion(stem + extension);
            if (bytes != null)
            {
                return bytes;
            }
        }

        return null;
    }

    private ArchiveEntry? FindCompanionEntry(string nameWithExtension)
    {
        var candidates = fileSystem.Entries
            .Where(candidate => string.Equals(
                EntryBasename(candidate.Name),
                nameWithExtension,
                StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (candidates.Length == 0)
        {
            return null;
        }

        var sourceDirectory = EntryDirectory(entry);
        return candidates.FirstOrDefault(candidate => string.Equals(
                   EntryDirectory(candidate),
                   sourceDirectory,
                   StringComparison.OrdinalIgnoreCase))
               ?? candidates[0];
    }

    private static string EntryBasename(string name)
    {
        var separator = name.LastIndexOfAny(['/', '\\']);
        return separator < 0 ? name : name[(separator + 1)..];
    }

    private static string EntryDirectory(ArchiveEntry value)
    {
        if (!string.IsNullOrEmpty(value.Directory))
        {
            return value.Directory.Replace('\\', '/').Trim('/');
        }

        var normalized = value.Name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? string.Empty : normalized[..separator].Trim('/');
    }
}
