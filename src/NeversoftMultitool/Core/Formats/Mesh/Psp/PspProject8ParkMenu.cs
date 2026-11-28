// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>The career and classic pages of the Project 8 PSP level selector.</summary>
internal static class PspProject8ParkMenu
{
    internal static IEnumerable<Thps3ProQb.Value> Rows(Thps3ProQb menu) =>
        menu.RequireGlobal("level_select_menu_level_info").Elements()
            .Concat(menu.RequireGlobal("level_select_menu_classic_level_info").Elements());

    internal static AssetSource? ReadPoster(PspProject8ParkArtwork? artwork, Thps3ProQb.Value row,
        PspLevelCompositionManifest.Entry owner, CancellationToken token)
    {
        try
        {
            return artwork?.Find(row.Field("poster")?.Key, owner.LoadingScreen, token);
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return null;
        }
    }
}
