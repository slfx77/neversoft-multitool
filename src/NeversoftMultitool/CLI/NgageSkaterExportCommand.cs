// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.CLI;

internal static class NgageSkaterExportCommand
{
    internal static bool TryRun(string input, string? id, TextWriter output,
        Action<MeshImportRequest, IReadOnlyList<string?>> write, CancellationToken token)
    {
        if (NgageSkaterCatalog.FindArchivePath(input) is not { } path)
        {
            return false;
        }

        var archive = ArchiveAssetBackend.TryOpen(path);
        try
        {
            var actors = archive is null ? [] : NgageSkaterCatalog.ReadArchive(archive, token).ToArray();
            if (actors.Length == 0)
            {
                throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingRoster"));
            }
            if (id is null)
            {
                var displayed = 0;
                foreach (var actor in actors)
                {
                    if (NgageSkaterCatalog.ReadSelectClip(actor, token) is not null)
                    {
                        output.WriteLine($"{actor.Id}\t{actor.Name}");
                        displayed++;
                    }
                }
                if (displayed == 0)
                {
                    throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingRoster"));
                }
                return true;
            }
            var selected = actors.FirstOrDefault(candidate => candidate.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
            var clip = NgageSkaterCatalog.ReadSelectClip(selected, token)
                ?? throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.MissingModel", selected.Source.EntryName));
            write(new MeshImportRequest
            {
                Source = selected.Source,
                FileName = selected.Source.EntryName,
                OutputStem = selected.Id,
                SourceKind = ModelSourceKind.Psx,
                PsxAnimationClips = [clip],
                PsxAnimationOptions = new(),
                CancellationToken = token
            }, [path]);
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
