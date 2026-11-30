// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool;

internal static class PgRiderRows
{
    internal static MeshFileEntry Create(AssetSource package, string packageHash)
    {
        var path = package.DisplayName;
        var name = $"Rider · {Path.GetFileNameWithoutExtension(package.EntryName)}";
        return new MeshFileEntry
        {
            FileName = name,
            FilePath = path + "::rider",
            RelativePath = name,
            Format = "Proving Ground J2ME",
            Source = package,
            PgRiderPackageHash = packageHash,
            ObjectCount = 0,
            MeshCount = 0,
            IsChecked = false
        };
    }

    internal static PgRiderPoseSource Open(MeshFileEntry entry, CancellationToken token) =>
        PgRiderPoseSource.Open(entry.Source,
            entry.PgRiderPackageHash ?? throw new InvalidOperationException("The selected row is not a Proving Ground J2ME rider."),
            token);
}
