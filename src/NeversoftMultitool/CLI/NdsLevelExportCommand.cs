// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.CLI;

/// <summary>Named DS level exports retain each cartridge and its GOB through the ordinary model writer.</summary>
internal static class NdsLevelExportCommand
{
    /// <summary>Handles an explicit cartridge or cartridges inside a selected installation folder.</summary>
    /// <exception cref="OperationCanceledException">The operation was cancelled before publication.</exception>
    /// <exception cref="InvalidDataException">The selected cartridge has no named level or the selector is ambiguous.</exception>
    internal static bool TryRun(string path, string? name, LevelMeshCommand.ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        var cartridges = FindCartridges(path, token);
        if (cartridges.Length == 0)
        {
            return false;
        }
        var inputs = new List<IAsyncDisposable>();
        Exception? failure = null;
        try
        {
            var levels = new List<(NdsLevelCatalog.Level Level, string Cartridge)>();
            foreach (var cartridge in cartridges)
            {
                token.ThrowIfCancellationRequested();
                if (OpenRetained(cartridge, Directory.Exists(path), inputs, token) is not { Type: ArchiveAssetType.Gob } gob)
                {
                    continue;
                }
                levels.AddRange(ReadLevels(gob, token).Select(level => (level, cartridge)));
            }
            if (levels.Count == 0 && Directory.Exists(path))
            {
                // An unrelated/unsupported cartridge must not shadow another platform's folder route.
                return false;
            }
            var selected = name is null ? levels : Select(levels, name);
            var parks = selected.OrderBy(row => row.Cartridge, StringComparer.Ordinal)
                .ThenBy(row => row.Level.Name, StringComparer.Ordinal)
                .Select(row => new LevelMeshCommand.Park(NdsSetNames.DisplayName(row.Level.Name),
                    NdsSetNames.ToStem(NdsSetNames.DisplayName(row.Level.Name)), row.Level.Source)).ToArray();
            LevelMeshCommand.RunNamed(parks, ModelSourceKind.NdsLevel,
                name is null ? null : parks[0].Stem, options, invocation, token);
            return true;
        }
        catch (Exception error)
        {
            failure = error;
            // Failed export/admission work must retire before any borrowed cartridge data.
            var pending = error.Data[MeshExportCliOptions.PendingRetirementDataKey] as IAsyncDisposable ??
                          error.Data[StreamingMediaProcess.RetirementDataKey] as IAsyncDisposable;
            if (pending is not null)
            {
                error.Data[MeshExportCliOptions.PendingRetirementDataKey] =
                    new MediaInputOwner([pending, .. inputs.AsEnumerable().Reverse()]);
                inputs.Clear();
            }
            throw;
        }
        finally
        {
            Retire(inputs, failure);
        }
    }

    /// <summary>Transfers the cartridge into the ordered retirement list before exposing a borrowed backend.</summary>
    private static ArchiveAssetBackend? OpenRetained(string path, bool optional, List<IAsyncDisposable> inputs,
        CancellationToken token)
    {
        IArchiveFileSystem? unowned = null;
        try
        {
            unowned = Open(path, optional, token);
            if (unowned is null)
            {
                return null;
            }
            var retained = unowned;
            inputs.Add(new ExploreArchiveOwner(retained));
            unowned = null;
            return ArchiveAssetBackend.TryBorrowLegacy(retained);
        }
        finally
        {
            unowned?.Dispose();
        }
    }

    /// <summary>Optional folder candidates cannot replace a working platform route with a format error.</summary>
    private static IArchiveFileSystem? Open(string path, bool optional, CancellationToken token)
    {
        try
        {
            return NdsContainer.Open(path);
        }
        catch (Exception error) when (optional && !MeshExportCliOptions.HasPendingRetirement(error) &&
            error.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable &&
            error is IOException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Resolves a gallery name or authored stem without conflating cartridges with the same park.</summary>
    /// <exception cref="InvalidDataException">No unique named park exists in the retained sources.</exception>
    internal static List<(NdsLevelCatalog.Level Level, string Cartridge)> Select(
        List<(NdsLevelCatalog.Level Level, string Cartridge)> levels, string name)
    {
        var selected = levels.Where(row => NdsLevelCatalog.MatchesName(row.Level.Name, name) ||
            NdsSetNames.ToStem(NdsSetNames.DisplayName(row.Level.Name))
                .Equals(name, StringComparison.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name));
        }
        if (selected.Count > 1)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.AmbiguousCartridge", name,
                string.Join(", ", selected.Select(row => row.Cartridge).Distinct(StringComparer.Ordinal))));
        }
        return selected;
    }

    /// <summary>Finds original cartridges only; direct files never borrow a sibling cartridge's menu.</summary>
    internal static string[] FindCartridges(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(path))
        {
            return Path.GetExtension(path).Equals(".nds", StringComparison.OrdinalIgnoreCase) ? [path] : [];
        }
        var result = new List<string>();
        foreach (var file in Directory.EnumerateFiles(path, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        }))
        {
            token.ThrowIfCancellationRequested();
            if (Path.GetExtension(file).Equals(".nds", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(file);
            }
        }
        return result.Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>Uses the same named sets and geometry measurement as the Levels gallery.</summary>
    private static IEnumerable<NdsLevelCatalog.Level> ReadLevels(ArchiveAssetBackend gob, CancellationToken token)
    {
        var naming = NdsModelNaming.For(gob.FileSystem);
        var pieces = new List<NdsLevelCatalog.Piece>();
        foreach (var (set, members) in NdsLevelComposer.GroupSets(gob.FileSystem, token))
        {
            token.ThrowIfCancellationRequested();
            if (!naming.Sets.TryGetValue(set, out var name) || !NdsSetNames.IsLevel(name))
            {
                continue;
            }
            foreach (var (id, entry) in members)
            {
                token.ThrowIfCancellationRequested();
                var source = new ArchiveAssetSource(gob, entry);
                try
                {
                    if (NdsLevelCatalog.ReadGeometry(source) is { } geometry)
                    {
                        pieces.Add(new NdsLevelCatalog.Piece(source, naming.StemFor(set, id) ?? source.EntryName,
                            geometry.Groups, geometry.Triangles));
                    }
                }
                catch (Exception error) when (error is InvalidDataException or IOException or OverflowException)
                {
                    // Match optional unreadable-piece handling in the existing gallery catalog.
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return NdsLevelCatalog.FromScannedPieces(pieces, token);
    }

    /// <summary>Retires children before cartridges and preserves retry ownership if cleanup fails.</summary>
    private static void Retire(List<IAsyncDisposable> inputs, Exception? original)
    {
        if (inputs.Count == 0)
        {
            return;
        }
        var owner = new MediaInputOwner(inputs.AsEnumerable().Reverse().ToArray());
        try
        {
            owner.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch (Exception cleanup)
        {
            var failure = original is null ? cleanup : new AggregateException(original, cleanup);
            failure.Data[MeshExportCliOptions.PendingRetirementDataKey] = owner;
            throw failure;
        }
    }
}
