// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool;

internal static class J2meRiderRows
{
    internal static MeshFileEntry Create(AssetSource package, string packageHash)
    {
        return CreateRow(package, Path.GetFileNameWithoutExtension(package.EntryName), packageHash);
    }

    internal static MeshFileEntry? TryCreateProject8(AssetSource source, CancellationToken token)
    {
        if (!P8RiderPoseSource.IsOriginal(source, token))
        {
            return null;
        }

        var name = Path.GetFileNameWithoutExtension(source.EntryName);
        if (source is FileSystemAssetSource file && file.EntryName == "a.class" &&
            Directory.GetParent(file.FileSystemPath) is { } directory)
        {
            name = directory.Name.Equals("Contents", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } install
                ? install.Name
                : directory.Name;
        }

        return CreateRow(source, name, null);
    }

    private static MeshFileEntry CreateRow(AssetSource package, string ownerName, string? pgPackageHash)
    {
        var name = $"Rider · {ownerName}";
        return new MeshFileEntry
        {
            FileName = name,
            FilePath = package.DisplayName + "::rider",
            RelativePath = name,
            Format = pgPackageHash is null ? "Project 8 J2ME" : "Proving Ground J2ME",
            Source = package,
            PgRiderPackageHash = pgPackageHash,
            IsP8J2meRider = pgPackageHash is null,
            ObjectCount = 0,
            MeshCount = 0,
            IsChecked = false
        };
    }

    internal static IJ2meRiderPoseSource Open(MeshFileEntry entry, CancellationToken token)
    {
        if (entry.IsP8J2meRider)
        {
            return P8RiderPoseSource.Open(entry.Source, token);
        }

        return PgRiderPoseSource.Open(entry.Source,
            entry.PgRiderPackageHash ?? throw new InvalidOperationException("The selected row is not a J2ME rider."),
            token);
    }
}
