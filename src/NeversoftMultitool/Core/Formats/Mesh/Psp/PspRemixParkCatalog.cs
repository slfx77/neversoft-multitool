// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Level = NeversoftMultitool.Core.Formats.Mesh.Psp.PspLevelCompositionManifest.Entry;
using Scene = NeversoftMultitool.Core.Formats.Mesh.Psp.PspRemixParkSources.Scene;
using Game = NeversoftMultitool.Core.Formats.Mesh.Psp.PspLevelCompositionManifest.Game;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>The PSP frontends' playable locations, with scene ownership from the same game's level scripts.</summary>
internal static class PspRemixParkCatalog
{
    internal sealed record Park(int MenuIndex, string Name, string LevelStem, string StructureName, AssetSource Main,
        AssetSource? Sky, AssetSource? OuterShell, AssetSource? Artwork)
    {
        internal Game Game { get; init; } = PspLevelCompositionManifest.Game.Thug2Remix;
        internal IReadOnlyList<ArchiveEntry> MainOccurrences { get; init; } = [];
        internal IReadOnlyList<ArchiveEntry> SkyOccurrences { get; init; } = [];
        internal IReadOnlyList<ArchiveEntry> OuterShellOccurrences { get; init; } = [];
        internal AssetSource? NetworkMain { get; init; }
        internal IReadOnlyList<ArchiveEntry> NetworkMainOccurrences { get; init; } = [];
        internal bool IsNetworkVariant { get; init; }
    }

    /// <summary>Includes the separate network scene when this menu location has an original network member.</summary>
    internal static IEnumerable<Park> WithNetworkVariants(IEnumerable<Park> locations)
    {
        foreach (var park in locations)
        {
            yield return park;
            if (park.NetworkMain is { } network)
            {
                yield return park with
                {
                    LevelStem = park.LevelStem + "_net",
                    Main = network,
                    MainOccurrences = park.NetworkMainOccurrences,
                    NetworkMain = null,
                    NetworkMainOccurrences = [],
                    IsNetworkVariant = true
                };
            }
        }
    }

    /// <summary>Maps named selections and their raw component rows to occurrences in one original WAD.</summary>
    internal static Dictionary<ArchiveEntry, Park?> MapArchiveRows(ArchiveAssetBackend backend,
        IEnumerable<Park> selections, CancellationToken token)
    {
        var rows = new Dictionary<ArchiveEntry, Park?>();
        foreach (var park in selections)
        {
            token.ThrowIfCancellationRequested();
            if (park.Main is not ArchiveAssetSource main || !ReferenceEquals(main.Backend, backend))
            {
                continue;
            }
            rows[main.Entry] = park;
            foreach (var entry in park.MainOccurrences.Concat(park.SkyOccurrences).Concat(park.OuterShellOccurrences))
            {
                rows.TryAdd(entry, null);
            }
        }
        return rows;
    }

    internal static string? FindLooseSource(string input) => PspRemixParkPaths.FindLooseSource(input);
    internal static string? FindDisc(string input) => PspRemixParkPaths.FindDisc(input);

    /// <summary>Opens a named selection only when each multiply placed WAD scene has one distinct content.</summary>
    /// <remarks>Listing uses HED metadata for scene occurrences. An explicitly opened raw occurrence remains independent.</remarks>
    internal static AssetSource ResolveMain(Park park, CancellationToken token = default)
    {
        if (!PspRemixParkSources.HasIdenticalCopies(park.Main, park.MainOccurrences, token) ||
            !PspRemixParkSources.HasIdenticalCopies(park.Sky, park.SkyOccurrences, token) ||
            !PspRemixParkSources.HasIdenticalCopies(park.OuterShell, park.OuterShellOccurrences, token))
        {
            throw new InvalidDataException($"The PSP park {park.LevelStem} has conflicting WAD scene occurrences.");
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
        var game = Identify(sources);
        if (game is null)
        {
            return [];
        }
        QbFile? qb;
        QbFile? menu;
        if (game == Game.Project8)
        {
            (qb, menu) = PspProject8ParkPackage.ReadScripts(sources, token).GetValueOrDefault();
        }
        else
        {
            qb = sources.ReadQb(PspRemixParkPaths.Manifest, token);
            menu = sources.ReadQb(PspRemixParkPaths.Menu, token);
        }
        if (qb is null || menu is null ||
            !PspLevelCompositionManifest.TryParse(qb, game.Value, out var levels, token))
        {
            return [];
        }
        var definitions = levels.ToLookup(level => level.LoadScriptChecksum);
        var names = levels.ToLookup(level => level.LevelName, StringComparer.OrdinalIgnoreCase);
        var signs = game == Game.Thug2Remix ? PspRemixParkSigns.Read(sources, token) : null;
        var posters = game == Game.Project8 ? PspProject8ParkPackage.ReadArtwork(sources, token) : null;
        var result = new Dictionary<uint, Park>();
        var seen = new HashSet<uint>();
        var menuData = new Thps3ProQb(menu, token);
        var rows = game == Game.Project8 ? PspProject8ParkMenu.Rows(menuData) :
            menuData.RequireGlobal("level_select_menu_level_info").Elements();
        var index = 0;
        foreach (var row in rows)
        {
            token.ThrowIfCancellationRequested();
            var menuIndex = index++;
            try
            {
                if (game == Game.Project8 && row.Flag("DEVKIT_ONLY"))
                {
                    continue;
                }
                var loader = row.Require("level").Key;
                if (!seen.Add(loader))
                {
                    result.Remove(loader);
                    continue;
                }
                var title = row.Require("text").Text;
                if (string.IsNullOrWhiteSpace(title) || definitions[loader].Take(2).ToArray() is not [var owner] ||
                    owner.LevelName is not { } stem || names[stem].Count() != 1 ||
                    !OwnsScene(qb, owner, game.Value))
                {
                    continue;
                }
                if (sources.FindScene(stem, false, token, game.Value) is not { } main ||
                    !TryLayers(sources, game.Value, owner, token, out var sky, out var shell))
                {
                    continue;
                }
                var art = game == Game.Project8 ? PspProject8ParkMenu.ReadPoster(posters, row, owner, token) :
                    ReadSign(signs, row, token);
                var network = includeNetworkComponents ? ReadNetwork(sources, game.Value, stem, token) : null;
                result.Add(loader, new Park(menuIndex, title, stem, owner.StructureName, main.Source, sky?.Source, shell?.Source, art)
                {
                    Game = game.Value,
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

    private static Scene? ReadNetwork(PspRemixParkSources sources, Game game, string stem, CancellationToken token)
    {
        try
        {
            return sources.FindScene(stem, true, token, game);
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return null;
        }
    }

    private static Game? Identify(PspRemixParkSources sources)
    {
        var remix = sources.FindFile(PspRemixParkPaths.Manifest) is not null;
        var project8 = sources.FindFile(PspRemixParkPaths.Project8Package) is not null ||
            sources.IsLoose && sources.FindFile(PspRemixParkPaths.Project8Manifest) is not null;
        if (remix == project8)
        {
            return null;
        }
        return remix ? Game.Thug2Remix : Game.Project8;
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
        if (path is null || !selected.Backend.FileSystem.FindAllByName(selected.EntryName)
                .Any(entry => ReferenceEquals(selected.Entry, entry)))
        {
            return null;
        }
        return ResolveScene(new PspRemixParkSources(selected.Backend), selected, path, token);
    }

    /// <summary>Uses the original Project 8 QB package when its loose members have not been expanded.</summary>
    internal static PspLevelSceneSources? TryResolveScene(FileSystemAssetSource selected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = selected.FileSystemPath;
        if (PspRemixParkPaths.DataForLevel(path) is not { } root)
        {
            return null;
        }
        var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
        return ResolveScene(new PspRemixParkSources(root), selected, relative, token);
    }

    private static PspLevelSceneSources? ResolveScene(PspRemixParkSources sources, AssetSource selected,
        string relative, CancellationToken token)
    {
        var parts = relative.Split('/');
        var game = parts switch
        {
            [var levels, _, _] when Same(levels, "levels") => Game.Thug2Remix,
            [var worlds, var zones, _, _] when Same(worlds, "worlds") && Same(zones, "worldzones") => Game.Project8,
            _ => (Game?)null
        };
        if (game is null)
        {
            return null;
        }
        var stem = parts[^2];
        var file = parts[^1];
        var network = Same(file, stem + "_net" + PspLevelFile.Suffix);
        if (!network && !Same(file, stem + PspLevelFile.Suffix))
        {
            return null;
        }
        try
        {
            if (Identify(sources) != game)
            {
                return null;
            }
            var qb = game == Game.Project8 ? PspProject8ParkPackage.ReadManifest(sources, token) :
                sources.ReadQb(PspRemixParkPaths.Manifest, token);
            if (qb is null || !PspLevelCompositionManifest.TryParse(qb, game.Value, out var levels, token) ||
                levels.Where(level => Same(level.LevelName, stem)).Take(2).ToArray() is not [var owner] ||
                !OwnsScene(qb, owner, game.Value) ||
                !TryLayers(sources, game.Value, owner, token, out var sky, out var shell) ||
                (sky is not null && !PspRemixParkSources.HasIdenticalCopies(sky.Source, sky.Occurrences, token)) ||
                (shell is not null && !PspRemixParkSources.HasIdenticalCopies(shell.Source, shell.Occurrences, token)))
            {
                return null;
            }
            return new(game.Value, owner.StructureName, selected, sky?.Source, shell?.Source, network)
            {
                ManifestEntry = owner
            };
        }
        catch (Exception error) when (PspRemixParkSources.OptionalFailure(error))
        {
            return null;
        }
    }

    private static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool OwnsScene(QbFile qb, Level owner, Game game) =>
        (game != Game.Project8 || owner.IsStreamingLevel == true) && PspLevelCompositionManifest.TryValidateEntryLoader(qb, owner);

    private static bool TryLayers(PspRemixParkSources sources, Game game, Level owner, CancellationToken token,
        out Scene? sky, out Scene? shell)
    {
        sky = owner.SkyName is { } skyName ? sources.FindScene(skyName, false, token, game, sky: true) : null;
        shell = owner.OuterShellName is { } shellName ? sources.FindScene(shellName, false, token, game) : null;
        return (owner.SkyName is null || sky is not null) && (owner.OuterShellName is null || shell is not null);
    }
}
