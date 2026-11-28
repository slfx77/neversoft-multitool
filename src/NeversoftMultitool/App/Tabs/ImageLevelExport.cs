using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool;

internal static class ImageLevelExport
{
    internal static (int Width, int Height) WritePng(MeshFileEntry entry, ILevel2DSource source,
        Level2DLayer layer, string target, CancellationToken token)
    {
        if (source is Thps4J2MeLevel2DSource handset && ReferenceEquals(entry.Thps4J2MeLevel, handset))
        {
            return handset.ExportPng(target, layer, token);
        }
        if (entry.GbcLevelSource is { } gbc)
        {
            GbcLevelTabOperations.ExportPng(entry, layer, target, token);
            return (gbc.Width, gbc.Height);
        }

        if (source is not ZodiacLevel2DSource park || entry.Source is not ArchiveAssetSource member)
        {
            throw new ArgumentException("The level has no bound image source.", nameof(entry));
        }
        TransactionalOutputFile.WriteTransactionally(target, [member.Backend.ArchivePath], stage =>
        {
            var image = park.Render(layer, token) ?? throw new InvalidDataException("The park has no artwork.");
            ImageWriter.WritePng(stage, image.Width, image.Height, image.Rgba);
        }, token);
        return (park.Width, park.Height);
    }
}
