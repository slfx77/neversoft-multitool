// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gbc;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool;

internal static class SkaterSelectArtwork
{
    internal static IEnumerable<MeshFileEntry> GbcRows(AssetSource source, CancellationToken token)
    {
        IReadOnlyList<GbcSkaterCards.Actor> cards;
        try
        {
            cards = GbcSkaterCards.Read(source, token);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            cards = [];
        }
        foreach (var actor in cards)
        {
            yield return new MeshFileEntry
            {
                FileName = actor.Name, FilePath = source.DisplayName + "::skaters/" + actor.Id,
                RelativePath = actor.Name, Source = source, GbcSelectCard = actor, Format = "GBC Skater Select Art",
                ObjectCount = 0, MeshCount = 0, IsChecked = false
            };
        }
    }

    internal static DecodedImage Read(MeshFileEntry entry, int? size, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (entry.PgRiderPackageHash is not null)
        {
            var rider = PgRiderRows.Open(entry, token);
            var image = rider.RenderDefault(token);
            return size is { } extent ? ImageThumbnailFitter.Fit(image, extent, token) : image;
        }
        if (entry.GbcSelectCard is not { } card) return PspRemixSkaterRows.Read(entry, size, token);
        return size is { } pixels ? ImageThumbnailFitter.Fit(card.Image, pixels, token) : card.Image;
    }
}
