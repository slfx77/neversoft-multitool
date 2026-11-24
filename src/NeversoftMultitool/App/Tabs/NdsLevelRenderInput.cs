using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Resolves the same composed park as the Levels tab, retaining its cartridge and nested GOB.</summary>
internal static class NdsLevelRenderInput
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
            if (owner.BorrowArchive() is not { Type: ArchiveAssetType.Nds } cart)
                throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.LevelNeedsCart"));
            var matches = NdsLevelCatalog.ReadCartridge(cart, owner, token, name).Take(2).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException(CliHelp.Format(matches.Length == 0 ? "CLI.Console.MeshRender.UnknownLevel"
                    : "CLI.Console.MeshRender.AmbiguousLevel", name));
            var row = MeshConverterTabFileScanner.NdsLevelRow(matches[0], null);
            owner.CompleteScan();
            row.SourceLifetime = owner;
            return (row, inputs);
        }
        catch (Exception error)
        {
            AssetInputRetirement.RetireFailedAdmission(error, [inputs], nameof(NdsLevelRenderInput));
            throw;
        }
    }
}
