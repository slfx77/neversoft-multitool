// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Level = NeversoftMultitool.Core.Formats.Mesh.Psp.PspLevelCompositionManifest.Entry;
using Scene = NeversoftMultitool.Core.Formats.Mesh.Psp.PspRemixParkSources.Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>The Remix frontend's playable locations, with scene ownership from the same generation of levels.qb.</summary>
internal static class PspRemixParkCatalog
{
    internal sealed record Park(int MenuIndex, string Name, string LevelStem, string StructureName, AssetSource Main,
        AssetSource? Sky, AssetSource? OuterShell, AssetSource? Artwork)
    {
        internal IReadOnlyList<ArchiveEntry> MainOccurrences { get; init; } = [];
        internal IReadOnlyList<ArchiveEntry> SkyOccurrences { get; init; } = [];
        internal IReadOnlyList<ArchiveEntry> OuterShellOccurrences { get; init; } = [];
        internal AssetSource? NetworkMain { get; init; }
        internal IReadOnlyList<ArchiveEntry> NetworkMainOccurrences { get; init; } = [];
    }

    internal static string? FindLooseSource(string input) => PspRemixParkPaths.FindLooseSource(input);
    internal static string? FindDisc(string input) => PspRemixParkPaths.FindDisc(input);

    /// <summary>Opens a named selection only when each multiply placed WAD scene has one distinct content.</summary>
    /// <remarks>Catalog listing uses only HED metadata. An explicitly opened raw occurrence remains independent.</remarks>
    internal static AssetSource ResolveMain(Park park, CancellationToken token = default)
    {
        if (!PspRemixParkSources.HasIdenticalCopies(park.Main, park.MainOccurrences, token) ||
            !PspRemixParkSources.HasIdenticalCopies(park.Sky, park.SkyOccurrences, token) ||
            !PspRemixParkSources.HasIdenticalCopies(park.OuterShell, park.OuterShellOccurrences, token))
        {
            throw new InvalidDataException($"The Remix park {park.LevelStem} has conflicting WAD scene occurrences.");
        }
        return park.Main;
    }

    internal static IReadOnlyList<Park> ReadLoose(string input, CancellationToken token = default) =>
        ReadLoose(input, false, token);

    internal static IReadOnlyList<Park> ReadLoose(string input, bool includeNetworkComponents, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return FindLooseSource(input) is { } manifest
                ? Read(new PspRemixParkSources(PspRemixParkPaths.DataForManifest(manifest)), includeNetworkComponents, token) : [];
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return [];
        }
    }

    /// <summary>Lists ordinary menu locations; archive-backed sources borrow this exact open backend.</summary>
    internal static IReadOnlyList<Park> ReadArchive(ArchiveAssetBackend backend, CancellationToken token = default) =>
        ReadArchive(backend, false, token);

    internal static IReadOnlyList<Park> ReadArchive(ArchiveAssetBackend backend, bool includeNetworkComponents, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            return PspRemixParkSources.IsDisc(backend) ? Read(new PspRemixParkSources(backend), includeNetworkComponents, token) : [];
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return [];
        }
    }

    private static Park[] Read(PspRemixParkSources sources, bool includeNetworkComponents, CancellationToken token)
    {
        if (sources.ReadQb(PspRemixParkPaths.Manifest, token) is not { } qb ||
            !PspLevelCompositionManifest.TryParse(qb, PspLevelCompositionManifest.Game.Thug2Remix, out var levels, token) ||
            sources.ReadQb(PspRemixParkPaths.Menu, token) is not { } menu)
        {
            return [];
        }
        var definitions = levels.ToLookup(level => level.LoadScriptChecksum);
        var names = levels.ToLookup(level => level.LevelName, StringComparer.OrdinalIgnoreCase);
        var signs = PspRemixParkSigns.Read(sources, token);
        var result = new Dictionary<uint, Park>();
        var seen = new HashSet<uint>();
        var rows = new Thps3ProQb(menu, token).RequireGlobal("level_select_menu_level_info").Elements();
        var index = 0;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var menuIndex = index++;
            try
            {
                var loader = row.Require("level").Key;
                if (!seen.Add(loader))
                {
                    result.Remove(loader);
                    continue;
                }
                var title = row.Require("text").Text;
                if (string.IsNullOrWhiteSpace(title) || definitions[loader].Take(2).ToArray() is not [var owner] ||
                    owner.LevelName is not { } stem || names[stem].Count() != 1 ||
                    !PspLevelCompositionManifest.TryValidateEntryLoader(qb, owner))
                {
                    continue;
                }
                if (sources.FindScene(stem, false, token) is not { } main ||
                    !TryLayers(sources, owner, token, out var sky, out var shell))
                {
                    continue;
                }
                var art = ReadSign(signs, row, token);
                var network = includeNetworkComponents ? ReadNetwork(sources, stem, token) : null;
                result.Add(loader, new Park(menuIndex, title, stem, owner.StructureName, main.Source, sky?.Source, shell?.Source, art)
                {
                    MainOccurrences = main.Occurrences,
                    SkyOccurrences = sky?.Occurrences ?? [],
                    OuterShellOccurrences = shell?.Occurrences ?? [],
                    NetworkMain = network?.Source,
                    NetworkMainOccurrences = network?.Occurrences ?? []
                });
            }
            catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
            {
                // One incomplete or unreadable location does not remove the other authored rows.
            }
        }
        token.ThrowIfCancellationRequested();
        return result.Values.OrderBy(park => park.MenuIndex).ToArray();
    }

    private static AssetSource? ReadSign(PspRemixParkSigns? signs, Thps3ProQb.Value row, CancellationToken token)
    {
        try
        {
            return signs is not null && row.Field("sign_texture") is { } sign
                ? signs.Find(sign.Key, token) : null;
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return null;
        }
    }

    private static Scene? ReadNetwork(PspRemixParkSources sources, string stem, CancellationToken token)
    {
        try
        {
            return sources.FindScene(stem, true, token);
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return null;
        }
    }

    /// <summary>
    /// Resolves the authored sky/shell for one explicitly selected WAD main, including the network variant.
    /// The original selected occurrence and its backend remain borrowed; no WAD is opened or retired here.
    /// </summary>
    internal static PspLevelSceneSources? TryResolveScene(ArchiveAssetSource selected, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!PspRemixParkSources.IsDisc(selected.Backend) || selected.Entry is { IsCompressed: true } or { Size: <= 0 })
        {
            return null;
        }
        var path = AssetSource.NormalizeRelativeCompanionPath(selected.Entry.FullName);
        if (path?.Split('/') is not [var directory, var stem, var file] ||
            !directory.Equals("levels", StringComparison.OrdinalIgnoreCase) ||
            !selected.Backend.FileSystem.FindAllByName(file).Any(entry => ReferenceEquals(selected.Entry, entry)))
        {
            return null;
        }
        var network = file.Equals(stem + "_net" + PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase);
        if (!network && !file.Equals(stem + PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        try
        {
            var sources = new PspRemixParkSources(selected.Backend);
            if (sources.ReadQb(PspRemixParkPaths.Manifest, token) is not { } qb ||
                !PspLevelCompositionManifest.TryParse(qb, PspLevelCompositionManifest.Game.Thug2Remix, out var levels, token) ||
                levels.Where(level => string.Equals(level.LevelName, stem, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray() is not [var owner] ||
                !PspLevelCompositionManifest.TryValidateEntryLoader(qb, owner) ||
                !TryLayers(sources, owner, token, out var sky, out var shell) ||
                (sky is not null && !PspRemixParkSources.HasIdenticalCopies(sky.Source, sky.Occurrences, token)) ||
                (shell is not null && !PspRemixParkSources.HasIdenticalCopies(shell.Source, shell.Occurrences, token)))
            {
                return null;
            }
            return new(PspLevelCompositionManifest.Game.Thug2Remix, owner.StructureName, selected,
                sky?.Source, shell?.Source, network);
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return null;
        }
    }

    private static bool TryLayers(PspRemixParkSources sources, Level owner, CancellationToken token,
        out Scene? sky, out Scene? shell)
    {
        sky = owner.SkyName is { } skyName ? sources.FindScene(skyName, false, token) : null;
        shell = owner.OuterShellName is { } shellName ? sources.FindScene(shellName, false, token) : null;
        return (owner.SkyName is null || sky is not null) && (owner.OuterShellName is null || shell is not null);
    }
}
