// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool;

/// <summary>Named frontend cards retain their original menu art and open the authored shop outfit when available.</summary>
internal static class PspRemixSkaterRows
{
    internal static IEnumerable<MeshFileEntry> Scan(IEnumerable<string> candidates, CancellationToken token)
    {
        var found = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            token.ThrowIfCancellationRequested();
            var remix = PspRemixSkaterPortraits.FindData(candidate);
            var data = remix ?? PspProject8SkaterPortraits.FindData(candidate);
            if (data is null || !found.Add(data))
            {
                continue;
            }

            var actors = remix is not null
                ? PspRemixSkaterPortraits.ReadFolder(data, token)
                : PspProject8SkaterPortraits.Read(new PspRemixParkSources(data), data, token, modelOwner: data);
            foreach (var actor in actors)
            {
                yield return Create(actor);
            }
        }
    }

    internal static MeshFileEntry Create(PspRemixSkaterPortraits.Actor actor) => new()
    {
        FileName = actor.Name,
        FilePath = actor.Artwork.DisplayName + "::skaters/" + actor.Id,
        RelativePath = actor.Name,
        Source = actor.Artwork,
        PspRemixPortrait = actor,
        Format = (actor.ModelOwner, actor.IsProject8) switch
        {
            (null, _) => "PSP Skater Portrait",
            (_, true) => XbxShopSkaterSceneAdapter.P8PspFormat,
            _ => XbxShopSkaterSceneAdapter.RemixFormat
        },
        ScannedSkaterIdentity = actor.ModelOwner is { } selection ? $"{selection}::skater/{actor.Id}" : null,
        ObjectCount = 0,
        MeshCount = 0,
        IsChecked = false
    };

    internal static DecodedImage Read(MeshFileEntry row, int? pixels, CancellationToken token)
    {
        var portrait = row.PspRemixPortrait is { IsProject8: true }
            ? PspProject8SkaterPortraits.ReadImage(row.Source, token)
            : PspRemixSkaterPortraits.ReadImage(row.Source, token);
        return pixels is { } size ? ImageThumbnailFitter.Fit(portrait, size, token) : portrait;
    }
}
