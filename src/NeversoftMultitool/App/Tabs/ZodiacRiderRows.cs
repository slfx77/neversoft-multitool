// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool;

internal static class ZodiacRiderRows
{
    internal const string Format = "THPS4 Zodiac Rider";

    internal static MeshFileEntry? Create(ArchiveAssetBackend archive, string? folder)
    {
        if (ZodiacRiderNativeSource.Find(archive) is not { } source)
        {
            return null;
        }

        var relativeArchive = folder is null ? archive.DisplayPath : Path.GetRelativePath(folder, archive.ArchivePath);
        return new MeshFileEntry
        {
            FileName = "Tony Hawk",
            FilePath = source.DisplayName,
            RelativePath = $"{relativeArchive}::{source.Entry.FullName}",
            Format = Format,
            Source = source,
            ObjectCount = 0,
            MeshCount = 0
        };
    }
}
