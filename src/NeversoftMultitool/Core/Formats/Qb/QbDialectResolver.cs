using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Core.Formats.Qb;

internal enum QbDialect
{
    Standard,
    Thps4
}

/// <summary>Identifies the classic QB dialect from its game installation or original disc archive.</summary>
internal static class QbDialectResolver
{
    internal static QbDialect ForFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return QbDialect.Standard;
        for (var directory = new FileInfo(path).Directory; directory?.Parent is { } parent; directory = parent)
        {
            if (directory.Name.Equals("SKATE4", StringComparison.OrdinalIgnoreCase)
                && HasMarker(parent, "SKATE4.WAD") && HasMarker(parent, "SKATE4.HED"))
                return QbDialect.Thps4;

            if (directory.Name.Equals("data", StringComparison.OrdinalIgnoreCase)
                && HasMarker(parent, "Skate4.exe"))
                return QbDialect.Thps4;
        }
        return QbDialect.Standard;
    }

    private static bool HasMarker(DirectoryInfo owner, string fileName)
    {
        try
        {
            return FileSystemAssetSource.FindRelativeFile(owner.FullName, fileName) is not null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static QbDialect ForArchive(IArchiveFileSystem archive)
    {
        while (archive.Parent is { } parent) archive = parent;
        var path = archive.ContainerPath;
        if (string.IsNullOrWhiteSpace(path)) return QbDialect.Standard;
        // The opened WAD already captured its HED. Its original name and type survive moving the files.
        if (archive.Type == ArchiveAssetType.Wad
            && Path.GetFileName(path).Equals("SKATE4.WAD", StringComparison.OrdinalIgnoreCase))
            return QbDialect.Thps4;

        return archive.Type is ArchiveAssetType.Pre or ArchiveAssetType.CompressedPre
            ? ForFile(path) : QbDialect.Standard;
    }
}
