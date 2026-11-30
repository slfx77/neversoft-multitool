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
            if (PspRemixSkaterPortraits.FindData(candidate) is not { } data || !found.Add(data))
            {
                continue;
            }
            foreach (var actor in PspRemixSkaterPortraits.ReadFolder(data, token))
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
        Format = actor.Model is null ? "PSP Skater Portrait" : XbxShopSkaterSceneAdapter.RemixFormat,
        ScannedSkaterIdentity = actor.Model is { } selection ? $"{selection.Owner}::skater/{actor.Id}" : null,
        ObjectCount = 0,
        MeshCount = 0,
        IsChecked = false
    };

    internal static DecodedImage Read(MeshFileEntry row, int? pixels, CancellationToken token)
    {
        var portrait = PspRemixSkaterPortraits.ReadImage(row.Source, token);
        return pixels is { } size ? ImageThumbnailFitter.Fit(portrait, size, token) : portrait;
    }
}
