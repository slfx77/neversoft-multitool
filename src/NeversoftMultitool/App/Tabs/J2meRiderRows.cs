// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool;

internal static class J2meRiderRows
{
    internal sealed record Selection(string OwnerName, Func<CancellationToken, IJ2meRiderPoseSource> Open);

    internal static MeshFileEntry Create(AssetSource package, string packageHash)
    {
        return CreateRow(package, "Proving Ground J2ME", new Selection(GetOwnerName(package),
            token => PgRiderPoseSource.Open(package, packageHash, token)));
    }

    internal static MeshFileEntry? TryCreateProject8(AssetSource source, CancellationToken token)
    {
        if (!P8RiderPoseSource.IsOriginal(source, token))
        {
            return null;
        }

        return CreateRow(source, "Project 8 J2ME", new Selection(GetOwnerName(source),
            readToken => P8RiderPoseSource.Open(source, readToken)));
    }

    internal static MeshFileEntry? TryCreateThaw(AssetSource primary, IArchiveFileSystem bundle, AssetSource? package,
        CancellationToken token)
    {
        return ThawRiderPoseSource.TryBind(primary, bundle, token) is { } open
            ? CreateRow(primary, "American Wasteland J2ME", new Selection(GetOwnerName(package ?? primary), open))
            : null;
    }

    private static string GetOwnerName(AssetSource source)
    {
        if (source is FileSystemAssetSource file &&
            (file.EntryName.Equals("a.class", StringComparison.OrdinalIgnoreCase) || JamdatArchive.IsFirstChunk(file.EntryName)) &&
            Directory.GetParent(file.FileSystemPath) is { } directory)
        {
            return directory.Name.Equals("Contents", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } install
                ? install.Name
                : directory.Name;
        }

        return Path.GetFileNameWithoutExtension(source.EntryName);
    }

    private static MeshFileEntry CreateRow(AssetSource source, string format, Selection selection)
    {
        var name = $"Rider · {selection.OwnerName}";
        return new MeshFileEntry
        {
            FileName = name,
            FilePath = source.DisplayName + "::rider",
            RelativePath = name,
            Format = format,
            Source = source,
            J2meRider = selection,
            ObjectCount = 0,
            MeshCount = 0,
            IsChecked = false
        };
    }

    internal static IJ2meRiderPoseSource Open(MeshFileEntry entry, CancellationToken token) =>
        entry.J2meRider?.Open(token) ?? throw new InvalidOperationException("The selected row is not a J2ME rider.");
}
