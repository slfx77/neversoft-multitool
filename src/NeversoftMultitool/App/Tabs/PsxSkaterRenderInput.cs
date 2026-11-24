// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool;

/// <summary>Retains the chosen PlayStation model and its install's original companion sources through capture.</summary>
internal static class PsxSkaterRenderInput
{
    internal static async Task<(MeshFileEntry Row, MediaInputOwner Inputs)> OpenAsync(
        string executable, string id, CancellationToken token)
    {
        var install = Path.GetDirectoryName(Path.GetFullPath(executable))!;
        var skater = ThpsPsxInstall.ReadRoster(executable, token).SingleOrDefault(candidate =>
            Path.GetFileNameWithoutExtension(candidate.GameplayFile).Equals(id, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.UnknownPsxId", id));
        var session = new BrowserSession();
        var inputs = new MediaInputOwner(session);
        try
        {
            await session.ReplaceAsync(new FolderAssetSource(install), token).ConfigureAwait(false);
            var owner = new ExploreSourceLifetime(session.Current!);
            inputs = new MediaInputOwner(owner, inputs);
            owner.ValidateScanSource(install, directory: true);
            var row = ThpsPsxSkaterRows.Resolve(install, install, skater, new ThpsPsxInstallDiscs(owner, token), token)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.MissingModel", skater.GameplayFile));
            if (row.Source.FileSystemPath is not null)
                inputs = new MediaInputOwner(new ExploreArchiveOwner(row.Source.OpenRead(token)), inputs);
            owner.CompleteScan();
            row.SourceLifetime = owner;
            return (row, inputs);
        }
        catch (Exception error)
        {
            AssetInputRetirement.RetireFailedAdmission(error, [inputs], nameof(PsxSkaterRenderInput));
            throw;
        }
    }
}
