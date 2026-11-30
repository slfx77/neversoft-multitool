using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Resolves a v4 PS3 skin's VRAM from the matching entry in the retail split PAKs.</summary>
internal static class ProvingGroundPs3SkinSource
{
    private const uint SkinType = 0x64112E85;
    private const uint VramType = 0x777DB6D3;
    private const string PrimarySuffix = ".pak.ps3";
    private const string VramSuffix = "_vram.pak.ps3";

    internal static byte[]? TryRead(AssetSource source, byte[] data, string companionName, CancellationToken token)
    {
        if (data.Length < 0x30 || data[0x20] != 4 || data[0x21] != 0x10 ||
            !companionName.EndsWith(".skiv.ps3", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        if (source is ArchiveAssetSource archived && archived.Backend.Type == ArchiveAssetType.Pak &&
            archived.Backend.FileSystem.Parent is null && IsSkin(archived.Entry))
        {
            return ReadTwin(archived.Backend.FileSystem, archived.Entry, token);
        }
        if (source is not FileSystemAssetSource file)
        {
            return null;
        }

        var fullPath = Path.GetFullPath(file.FileSystemPath);
        var owner = new FileInfo(fullPath).Directory;
        while (owner is not null && !owner.Name.EndsWith(".pak", StringComparison.OrdinalIgnoreCase))
        {
            owner = owner.Parent;
        }
        if (owner?.Parent is not { } parent ||
            FileSystemAssetSource.FindRelativeFile(parent.FullName, owner.Name + ".ps3") is not { } primaryPath)
        {
            return null;
        }

        using var primary = ArchiveFileSystem.TryOpen(primaryPath);
        if (primary?.Type != ArchiveAssetType.Pak)
        {
            return null;
        }
        var relative = Path.GetRelativePath(owner.FullName, fullPath).Replace('\\', '/');
        var skin = Unique(primary.Entries, entry => IsSkin(entry) && entry.Size == data.Length &&
            entry.FullName.Replace('\\', '/').Equals(relative, StringComparison.OrdinalIgnoreCase), token);
        if (skin is null)
        {
            // Expanded retail files may carry a resolved QbKey name when the running
            // installation exposes a numeric filename. Match that same original name key.
            if (relative.Contains('/') || !relative.EndsWith(".skin.ps3", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            var stem = relative[..^".skin.ps3".Length];
            var crc = NeversoftMultitool.Core.QbKey.QbKey.HashLower(stem);
            skin = Unique(primary.Entries, entry => IsSkin(entry) && entry.Size == data.Length &&
                entry.Directory.Length == 0 && entry.PakNameChecksum == crc, token);
        }
        return skin is null ? null : ReadTwin(primary, skin, token);
    }

    private static bool IsSkin(ArchiveEntry entry) =>
        entry.PakTypeHash == SkinType && entry.PakFullNameChecksum != 0 && entry.PakAssetChecksum != 0 &&
        !entry.InCompanion && entry.Size is > 0 and <= int.MaxValue;

    private static byte[]? ReadTwin(IArchiveFileSystem primary, ArchiveEntry skin, CancellationToken token)
    {
        var path = primary.ContainerPath;
        if (!path.EndsWith(PrimarySuffix, StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(VramSuffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // A primary PG package lists the graphics payload as an entry, even when
        // its offset points inside a CPU entry. The second package repeats the same
        // type, resource key, owner, basename key and extent with its actual offset.
        bool IsDeclaredTwin(ArchiveEntry entry) =>
            entry.PakTypeHash == VramType && entry.PakParentChecksum == skin.PakFullNameChecksum &&
            entry.PakAssetChecksum == skin.PakAssetChecksum && entry.PakNameChecksum == skin.PakNameChecksum &&
            entry.PakFullNameChecksum != 0 && !entry.InCompanion && entry.Size is > 0 and <= int.MaxValue;

        var declared = Unique(primary.Entries, IsDeclaredTwin, token);
        if (declared is null)
        {
            return null;
        }
        var vramName = Path.GetFileName(path)[..^PrimarySuffix.Length] + VramSuffix;
        if (FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(Path.GetFullPath(path))!, vramName) is not { } twin)
        {
            return null;
        }
        using var vram = ArchiveFileSystem.TryOpen(twin);
        if (vram?.Type != ArchiveAssetType.Pak)
        {
            throw new InvalidDataException("The original Proving Ground PS3 VRAM package could not be read.");
        }
        var payload = Unique(vram.Entries, entry => IsDeclaredTwin(entry) &&
            entry.PakFullNameChecksum == declared.PakFullNameChecksum && entry.PakFlags == declared.PakFlags &&
            entry.Size == declared.Size, token)
            ?? throw new InvalidDataException("The Proving Ground PS3 VRAM package lacks the selected skin's declared entry.");
        token.ThrowIfCancellationRequested();
        var bytes = vram.ReadEntry(payload);
        token.ThrowIfCancellationRequested();
        return bytes;
    }

    private static ArchiveEntry? Unique(IReadOnlyList<ArchiveEntry> entries, Func<ArchiveEntry, bool> match,
        CancellationToken token)
    {
        ArchiveEntry? result = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (!match(entry))
            {
                continue;
            }
            if (result is not null)
            {
                throw new InvalidDataException("The Proving Ground PS3 package has multiple entries for the selected skin.");
            }
            result = entry;
        }
        return result;
    }
}
