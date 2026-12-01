// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.N64;

namespace NeversoftMultitool.CLI;

internal static class N64SkaterExportCommand
{
    internal static bool TryRun(string path, string? id, TextWriter output, Action<MeshImportRequest> write,
        CancellationToken token)
    {
        var cartridge = FindCartridge(path, token);
        if (cartridge is null)
        {
            return false;
        }

        var archive = ArchiveAssetBackend.TryOpen(cartridge);
        try
        {
            if (archive is null)
            {
                throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingN64Roster"));
            }

            if (id is null)
            {
                foreach (var entry in ReadRoster(archive, token))
                {
                    output.WriteLine($"{entry.Id}\t{entry.Name}");
                }
                return true;
            }

            var skater = Select(archive, id, token);
            write(new MeshImportRequest
            {
                Source = skater.Source,
                FileName = skater.Source.EntryName,
                OutputStem = skater.Id,
                SourceKind = ModelSourceKind.N64Model,
                CancellationToken = token
            });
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

    internal static Thps2N64SkaterCatalog.Entry Select(ArchiveAssetBackend archive, string id, CancellationToken token) =>
        ReadRoster(archive, token).FirstOrDefault(entry => entry.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));

    private static IReadOnlyList<Thps2N64SkaterCatalog.Entry> ReadRoster(ArchiveAssetBackend archive,
        CancellationToken token)
    {
        var entries = Thps2N64SkaterCatalog.Read(archive, token);
        return entries.Count != 0 ? entries : throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingN64Roster"));
    }

    internal static string? FindCartridge(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(path))
        {
            return path.EndsWith(".z64", StringComparison.OrdinalIgnoreCase) && File.Exists(path) &&
                   Thps2N64SkaterCatalog.IsSupportedCartridge(path) ? path : null;
        }

        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive };
        var matches = new List<string>(2);
        foreach (var candidate in Directory.EnumerateFiles(path, "*.z64", options))
        {
            token.ThrowIfCancellationRequested();
            if (Thps2N64SkaterCatalog.IsSupportedCartridge(candidate))
            {
                matches.Add(candidate);
                if (matches.Count == 2)
                {
                    throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.AmbiguousN64Cartridge",
                        matches[0], matches[1]));
                }
            }
        }
        return matches.SingleOrDefault();
    }
}
