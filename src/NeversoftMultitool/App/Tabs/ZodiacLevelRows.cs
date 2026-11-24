using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Rendering.Level2d;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

internal static class ZodiacLevelRows
{
    internal const string Format = "THPS4 Zodiac Level";

    internal static MeshFileEntry Create(ArchiveAssetSource member, string folder)
    {
        var archivePath = member.Backend.ArchivePath;
        var relativeArchive = string.IsNullOrEmpty(folder)
            ? member.Backend.DisplayPath : Path.GetRelativePath(folder, archivePath);
        return new MeshFileEntry
        {
            FileName = ZodiacLevelCatalog.GetDisplayName(member.EntryName),
            FilePath = Path.Combine(Path.GetDirectoryName(archivePath)!, member.DisplayName),
            RelativePath = $"{relativeArchive}::{member.Entry.FullName}",
            Format = Format,
            Source = member,
            ObjectCount = 0,
            MeshCount = 0
        };
    }

    internal static DecodedImage MakeThumbnail(MeshFileEntry entry, int pixels, CancellationToken token)
    {
        var park = ZodiacLevel2DSource.Load(entry.Source, token);
        var image = park.RenderOverview(pixels, pixels, token);
        return new DecodedImage(image.Width, image.Height, image.Rgba);
    }
}
