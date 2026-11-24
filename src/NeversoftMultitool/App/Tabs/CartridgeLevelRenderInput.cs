using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Resolves a Levels row and retains the original cartridge, including any nested DS GOB.</summary>
internal static class CartridgeLevelRenderInput
{
    internal static async Task<(MeshFileEntry Row, MediaInputOwner Inputs)> OpenAsync(
        string path, string name, CancellationToken token)
    {
        var session = new BrowserSession();
        var inputs = new MediaInputOwner(session);
        try
        {
            await session.ReplaceAsync(new ExploreArchiveSource(path), token).ConfigureAwait(false);
            var owner = new ExploreSourceLifetime(session.Current!);
            inputs = new MediaInputOwner(owner, inputs);
            var cart = owner.BorrowArchive();
            if (cart is null || cart.Type is not (ArchiveAssetType.Nds or ArchiveAssetType.Gba))
                throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.LevelNeedsCart"));
            var candidates = cart.Type == ArchiveAssetType.Gba
                ? ReadGbaRows(cart, name, token)
                : NdsLevelCatalog.ReadCartridge(cart, owner, token, name)
                    .Select(level => MeshConverterTabFileScanner.NdsLevelRow(level, null));
            var matches = candidates.Take(2).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException(CliHelp.Format(matches.Length == 0 ? "CLI.Console.MeshRender.UnknownLevel"
                    : "CLI.Console.MeshRender.AmbiguousLevel", name));
            var row = matches[0];
            owner.CompleteScan();
            row.SourceLifetime = owner;
            return (row, inputs);
        }
        catch (Exception error)
        {
            AssetInputRetirement.RetireFailedAdmission(error, [inputs], nameof(CartridgeLevelRenderInput));
            throw;
        }
    }

    private static IEnumerable<MeshFileEntry> ReadGbaRows(ArchiveAssetBackend cart, string selector,
        CancellationToken token)
    {
        foreach (var member in cart.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!GbaLevelCarver.MatchesLevel(member, selector)) continue;
            var source = new ArchiveAssetSource(cart, member);
            var row = GbaMeshRows.TryCreate(source, MeshFileKind.GbaLevel, source.DisplayName, member.FullName);
            if (row is not null) yield return row;
        }
    }
}
