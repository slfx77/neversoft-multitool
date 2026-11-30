// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.CLI;

internal static class NdsSkaterExportCommand
{
    internal static bool TryRun(string path, string? id, TextWriter output, Action<MeshImportRequest> write,
        CancellationToken token)
    {
        return NdsCartridgeInputs.Run(inputs =>
        {
            var roster = NdsSkaterRoster.Open(path, inputs, token);
            if (roster is null) return false;
            if (id is null)
            {
                foreach (var (skater, _) in roster.Rows) output.WriteLine($"{skater.Id}\t{skater.DisplayName}");
                return true;
            }
            var selected = roster.Select(id);
            write(new MeshImportRequest
            {
                Source = selected.Source, FileName = selected.Source.EntryName, OutputStem = selected.Id,
                SourceKind = ModelSourceKind.NdsModel,
                NdsSkater = selected,
                CancellationToken = token
            });
            return true;
        });
    }
}

/// <summary>Named pros and their cartridge sources, owned by the caller until export or render retires.</summary>
internal sealed record NdsSkaterRoster(ExploreSourceLifetime Owner,
    IReadOnlyList<(NdsSkaterCatalog.Entry Skater, string Cartridge)> Rows)
{
    internal static NdsSkaterRoster? Open(string path, List<IAsyncDisposable> inputs, CancellationToken token)
    {
        var cartridges = NdsLevelExportCommand.FindCartridges(path, token);
        if (cartridges.Length == 0) return null;
        var folder = Directory.Exists(path);
        var directory = folder ? path : Path.GetDirectoryName(Path.GetFullPath(path))!;
        var session = new BrowserSession();
        inputs.Add(session);
        session.ReplaceAsync(new FolderAssetSource(directory), token).AsTask().GetAwaiter().GetResult();
        var owner = new ExploreSourceLifetime(session.Current!);
        inputs.Add(owner);
        var rows = new List<(NdsSkaterCatalog.Entry Skater, string Cartridge)>();
        foreach (var cartridge in cartridges)
        {
            token.ThrowIfCancellationRequested();
            if (OpenCartridge(owner, cartridge, folder, token) is { } cart)
                rows.AddRange(NdsSkaterCatalog.ReadCartridge(cart, owner, token).Select(skater => (skater, cartridge)));
        }
        owner.CompleteScan();
        if (rows.Count > 0) return new NdsSkaterRoster(owner, rows);
        if (folder) return null;
        throw new InvalidDataException(CliHelp.Get("CLI.MeshSkater.MissingNdsRoster"));
    }

    internal NdsSkaterCatalog.Entry Select(string id)
    {
        var matches = Rows.Where(row => row.Skater.Matches(id)).ToArray();
        if (matches.Length == 0)
            throw new InvalidDataException(CliHelp.Format("CLI.Console.MeshRender.UnknownSkaterId", id));
        if (matches.Length > 1)
            throw new InvalidDataException(CliHelp.Format("CLI.MeshSkater.AmbiguousCartridge", id,
                string.Join(", ", matches.Select(row => row.Cartridge).Distinct(StringComparer.Ordinal))));
        return matches[0].Skater;
    }

    private static ArchiveAssetBackend? OpenCartridge(ExploreSourceLifetime owner, string cartridge, bool optional,
        CancellationToken token)
    {
        try
        {
            return owner.OpenFolderArchive(cartridge, token, ".nds", ArchiveAssetType.Nds);
        }
        catch (Exception error) when (optional && !MeshExportCliOptions.HasPendingRetirement(error) &&
            error.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable &&
            error is IOException or InvalidDataException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }
}
