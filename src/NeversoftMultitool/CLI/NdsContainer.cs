using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.CLI;

/// <summary>
///     Opens the GOB container a DS command needs, whether it was handed the GOB
///     itself or its containing cartridge. Shared by the texture and mesh commands
///     because both need BOTH halves of a split asset in hand at once.
/// </summary>
internal static class NdsContainer
{
    public static IArchiveFileSystem? Open(string input)
    {
        var direct = ArchiveFileSystem.TryOpen(input);
        if (direct == null)
        {
            return null;
        }

        if (direct.Type == ArchiveAssetType.Gob)
        {
            return direct;
        }

        foreach (var entry in direct.Entries)
        {
            if (!entry.Name.EndsWith(".gob", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var nested = direct.TryOpenNested(entry);
            if (nested != null)
            {
                return new OwnedArchive(nested, direct);
            }
        }

        direct.Dispose();
        return null;
    }

    /// <summary>Keeps the parent cart alive for as long as the nested GOB is in use.</summary>
    private sealed class OwnedArchive(IArchiveFileSystem inner, IArchiveFileSystem owner)
        : IArchiveFileSystem
    {
        public string DisplayPath => inner.DisplayPath;
        public string ContainerPath => inner.ContainerPath;
        public ArchiveAssetType Type => inner.Type;
        public int NestingDepth => inner.NestingDepth;
        public IArchiveFileSystem? Parent => inner.Parent;
        public IReadOnlyList<ArchiveEntry> Entries => inner.Entries;

        public byte[] ReadEntry(ArchiveEntry entry)
        {
            return inner.ReadEntry(entry);
        }

        public ArchiveEntry? FindByPath(string relativePath)
        {
            return inner.FindByPath(relativePath);
        }

        public ArchiveEntry? FindByName(string basename)
        {
            return inner.FindByName(basename);
        }

        public IReadOnlyList<ArchiveEntry> FindAllByName(string basename)
        {
            return inner.FindAllByName(basename);
        }

        public IArchiveFileSystem? TryOpenNested(ArchiveEntry entry)
        {
            return inner.TryOpenNested(entry);
        }

        public void Dispose()
        {
            inner.Dispose();
            owner.Dispose();
        }
    }
}
