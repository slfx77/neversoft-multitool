// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.CLI;

/// <summary>Lists and exports the game regions registered by the original N-Gage triggers.</summary>
internal static class NgageLevelExportCommand
{
    internal static bool TryRun(string input, string? name, LevelMeshCommand.ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (NgageSkaterCatalog.FindArchivePath(input) is not { } path)
        {
            return false;
        }

        var archive = MeshExportCliOptions.ExecuteWithInputRetirement(() => ArchiveAssetBackend.TryOpen(path));
        try
        {
            var levels = archive is null ? [] : NgageLevelCatalog.ReadArchive(archive, token)
                .Select(source => new LevelMeshCommand.Park(source.EntryName,
                    Path.GetFileNameWithoutExtension(source.EntryName), source))
                .ToArray();
            LevelMeshCommand.RunNamed(levels, ModelSourceKind.Psx, name, options, invocation, token, [path]);
            return true;
        }
        catch (Exception failure) when (archive is not null && MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, archive.FileSystem);
            archive = null;
            throw;
        }
        finally
        {
            archive?.FileSystem.Dispose();
        }
    }
}
