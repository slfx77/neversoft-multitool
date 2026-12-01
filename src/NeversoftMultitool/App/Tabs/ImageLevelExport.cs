using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool;

internal static class ImageLevelExport
{
    internal static (int Width, int Height) WritePng(MeshFileEntry entry, ILevel2DSource source,
        Level2DLayer layer, string target, PgSceneCamera? camera, int? milliseconds, CancellationToken token)
    {
        if (source is HandsetLevel2DSource handset && ReferenceEquals(entry.HandsetLevel, handset))
        {
            return milliseconds is { } time
                ? handset.ExportPngAtTime(target, layer, time, token)
                : handset.ExportPng(target, layer, camera, token);
        }
        if (source is GbcLevel2DSource gbc)
        {
            return GbcLevelTabOperations.ExportPng(entry, gbc, layer, target, token);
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
