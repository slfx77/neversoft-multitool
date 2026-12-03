// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool;

internal static class ZodiacRiderRows
{
    internal const string Format = "THPS4 Zodiac Rider";

    internal static IEnumerable<MeshFileEntry> Read(ArchiveAssetBackend archive, string? folder)
    {
        if (ZodiacRiderNativeSource.Find(archive) is not { } source)
        {
            yield break;
        }

        var relativeArchive = folder is null ? archive.DisplayPath : Path.GetRelativePath(folder, archive.ArchivePath);
        var relativeMember = $"{relativeArchive}::{source.Entry.FullName}";
        for (var outfit = 0; outfit < ZodiacRiderAppearance.OutfitCount; outfit++)
        {
            var modelName = ZodiacRiderNativeSource.DocumentName(outfit);
            yield return new MeshFileEntry
            {
                FileName = outfit == 0 ? "Tony Hawk" : modelName,
                FilePath = outfit == 0 ? source.DisplayName : $"{source.DisplayName}/{modelName}",
                RelativePath = outfit == 0 ? relativeMember : $"{relativeMember}/{modelName}",
                Format = Format,
                Source = source,
                ZodiacOutfitIndex = outfit,
                ObjectCount = 0,
                MeshCount = 0
            };
        }
    }
}
