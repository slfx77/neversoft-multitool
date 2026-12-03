using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Assets;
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
        IAssetSource? pendingSource = null;
        try
        {
            var folder = Directory.Exists(path);
            token.ThrowIfCancellationRequested();
#pragma warning disable CA2000 // Publication transfers the source to BrowserSession. Failed publication retires it below.
            pendingSource = folder ? new FolderAssetSource(path) : new ExploreArchiveSource(path);
#pragma warning restore CA2000
            await session.ReplaceAsync(pendingSource, token).ConfigureAwait(false);
            pendingSource = null;
            var owner = new ExploreSourceLifetime(session.Current!);
            inputs = new MediaInputOwner(owner, inputs);
            var candidates = folder ? ReadNdsFolderRows(path, name, owner, token) : ReadCartridgeRows(name, owner, token);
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
            IAsyncDisposable[] failedInputs = pendingSource is not null && !ReferenceEquals(session.Current?.Source, pendingSource)
                ? [pendingSource, inputs]
                : [inputs];
            AssetInputRetirement.RetireFailedAdmission(error, failedInputs, nameof(CartridgeLevelRenderInput));
            throw;
        }
    }

    private static IEnumerable<MeshFileEntry> ReadCartridgeRows(string name, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        var cart = owner.BorrowArchive();
        if (cart is null || cart.Type is not (ArchiveAssetType.Nds or ArchiveAssetType.Gba))
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.LevelNeedsCart"));
        }

        return cart.Type == ArchiveAssetType.Gba ? ReadGbaRows(cart, name, token) :
            NdsLevelCatalog.ReadCartridge(cart, owner, token, name)
                .Select(level => MeshConverterTabFileScanner.NdsLevelRow(level, null));
    }

    private static IEnumerable<MeshFileEntry> ReadNdsFolderRows(string folder, string name, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        foreach (var path in NdsLevelExportCommand.FindCartridges(folder, token))
        {
            if (owner.OpenFolderArchive(path, token, ".nds", ArchiveAssetType.Nds) is not { } cart)
            {
                continue;
            }

            foreach (var level in NdsLevelCatalog.ReadCartridge(cart, owner, token, name))
            {
                yield return MeshConverterTabFileScanner.NdsLevelRow(level, folder);
            }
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
