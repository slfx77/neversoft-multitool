// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Assets;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Decoded PlayStation records, scoped to the exact file that supplied them.</summary>
internal sealed record PsxGameRecordSource(string Path)
{
    private const int MaximumBytes = 4 * 1024 * 1024;
    private const string TricksFileName = "tricks.bin";

    internal string? GameTitleKey { get; init; }
    internal IReadOnlyList<PsxLevelName> Levels { get; init; } = [];
    internal IReadOnlyList<IReadOnlyList<ThpsPsxLevelGoal>> Goals { get; init; } = [];
    internal IReadOnlyList<ThpsPsxSkater> Skaters { get; init; } = [];
    internal IReadOnlyList<SpiderManPsxCheat> Cheats { get; init; } = [];
    internal IReadOnlyList<SpiderManPsxBio> Bios { get; init; } = [];
    internal IReadOnlyList<TrickEntry> Tricks { get; init; } = [];
    internal IReadOnlyList<ThpsPsxGap> Gaps { get; init; } = [];
    internal IReadOnlyList<Thps3PsxMovie> Movies { get; init; } = [];
    internal IReadOnlyList<string> GameText { get; init; } = [];
    internal ThpsCreateParts? CreateParts { get; init; }
    internal IReadOnlyList<ThpsCreatePremade> Premades { get; init; } = [];

    /// <summary>Identifies the displayed game only when the decoded sources agree.</summary>
    internal static string? SingleGameTitleKey(IEnumerable<PsxGameRecordSource> files) =>
        files.Select(static file => file.GameTitleKey).OfType<string>().Distinct().Take(2).ToArray()
            is [var title] ? title : null;

    /// <summary>Identifies a loose level from the boot executable that lists its geometry file.</summary>
    internal static async Task<string?> TryReadGameTitleForLooseLevelAsync(string levelPath, CancellationToken token)
    {
        var levelFile = System.IO.Path.GetFileName(levelPath);
        foreach (var folder in PsxLevelNameInstall.Folders(levelPath))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (PsxLevelNameInstall.FindExecutable(folder, out var hasBootCandidates) is not { } executable)
                {
                    if (hasBootCandidates)
                    {
                        return null;
                    }

                    continue;
                }

                await using var source = new ExploreArchiveSource(executable);
                var records = await ReadAsync(source, token).ConfigureAwait(false);
                return SingleGameTitleKey(records.Where(record =>
                    ThpsPsxLevelCatalog.TryMatchName(record.Levels, levelFile, out _)));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                token.ThrowIfCancellationRequested();
                return null;
            }
        }

        return null;
    }

    /// <summary>Reads the supported executable and bio tables from a borrowed Explore source.</summary>
    internal static async Task<IReadOnlyList<PsxGameRecordSource>> ReadAsync(IAssetSource source, CancellationToken token,
        List<AssetReference>? linkAssets = null)
    {
        var result = new List<PsxGameRecordSource>();
        var overlays = new List<AssetReference>();
        var movieFiles = new HashSet<string>(source.PathComparer);
        byte[]? bytes = null;
        await foreach (var entry in source.EnumerateAsync(cancellationToken: token).ConfigureAwait(false))
        {
            var path = entry.Reference.Path;
            var name = System.IO.Path.GetFileName(path);
            if (linkAssets is not null && entry.Length != 0 && PsxRecordAssetLinks.IsLinkableFilename(name))
            {
                linkAssets.Add(entry.Reference);
            }
            if (name.EndsWith(".str", StringComparison.OrdinalIgnoreCase) && entry.Length != 0)
            {
                movieFiles.Add(path);
            }
            if (entry.Length is > MaximumBytes or 0)
            {
                continue;
            }
            if (name.Equals(ThpsCreatePremades.FileName, StringComparison.OrdinalIgnoreCase))
            {
                overlays.Add(entry.Reference);
                continue;
            }
            if (!name.Equals(SpiderManPsxBios.FileName, StringComparison.OrdinalIgnoreCase) &&
                !name.Equals(TricksFileName, StringComparison.OrdinalIgnoreCase) &&
                !name.Equals(ThpsCreatePartsFile.FileName, StringComparison.OrdinalIgnoreCase) &&
                !name.Equals(Thps4PsxGapOverlay.FileName, StringComparison.OrdinalIgnoreCase) &&
                !PsxLevelNameInstall.IsExecutableName(name))
            {
                continue;
            }

            bytes ??= new byte[MaximumBytes + 1];
            var count = await ReadBytesAsync(source, entry.Reference, bytes, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (count is > 0 and <= MaximumBytes && Decode(path, name, bytes.AsSpan(0, count)) is { } record)
            {
                result.Add(record);
            }
        }

        if (bytes is not null && overlays.Count > 0)
        {
            var parts = result.Where(static record => record.CreateParts is not null)
                .ToLookup(static record => Parent(record.Path), source.PathComparer);
            foreach (var overlay in overlays)
            {
                token.ThrowIfCancellationRequested();
                if (parts[Parent(overlay.Path)].Take(2).ToArray() is not [{ CreateParts: { } choices }])
                {
                    continue;
                }
                var count = await ReadBytesAsync(source, overlay, bytes, token).ConfigureAwait(false);
                if (count is > 0 and <= MaximumBytes)
                {
                    var presets = ThpsCreatePremades.Read(bytes.AsSpan(0, count), choices);
                    if (presets.Count > 0)
                    {
                        result.Add(new PsxGameRecordSource(overlay.Path) { Premades = presets });
                    }
                }
            }
        }
        for (var index = 0; index < result.Count; index++)
        {
            var file = result[index];
            if (file.Movies.Count > 0)
            {
                var parent = Parent(file.Path);
                result[index] = file with
                {
                    Movies = file.Movies.Select(movie => movie with { PresentInSource = movieFiles.Contains(parent + movie.Path) })
                        .ToArray()
                };
            }
        }
        RemoveNestedOverlayCopies(result, source.PathComparer);
        return result;
    }

    private static void RemoveNestedOverlayCopies(List<PsxGameRecordSource> files, StringComparer comparer)
    {
        var overlays = files.Where(static record =>
            record.Path.EndsWith(Thps4PsxGapOverlay.FileName, StringComparison.OrdinalIgnoreCase))
            .ToLookup(static record => record.Path, comparer);
        const string nested = "levelsel/" + Thps4PsxGapOverlay.FileName;
        files.RemoveAll(record => record.Path.EndsWith(nested, StringComparison.OrdinalIgnoreCase) &&
            overlays[record.Path[..^nested.Length] + Thps4PsxGapOverlay.FileName]
                .Any(parent => parent.Gaps.SequenceEqual(record.Gaps)));
    }

    private static string Parent(string path) => path[..(path.LastIndexOf('/') + 1)];

    private static async Task<int> ReadBytesAsync(IAssetSource source, AssetReference reference, byte[] bytes,
        CancellationToken token)
    {
        await using var stream = await source.OpenReadAsync(reference, token).ConfigureAwait(false);
        return await stream.ReadAtLeastAsync(bytes, bytes.Length, throwOnEndOfStream: false, cancellationToken: token)
            .ConfigureAwait(false);
    }

    private static PsxGameRecordSource? Decode(string path, string name, ReadOnlySpan<byte> bytes)
    {
        if (name.Equals(SpiderManPsxBios.FileName, StringComparison.OrdinalIgnoreCase))
        {
            var sheets = SpiderManPsxBios.Read(bytes);
            return sheets.Count == 0 ? null : new PsxGameRecordSource(path) { Bios = sheets };
        }
        if (name.Equals(TricksFileName, StringComparison.OrdinalIgnoreCase))
        {
            return TricksFile.Parse(bytes) is { Tricks.Count: > 0 } tricks
                ? new PsxGameRecordSource(path) { Tricks = tricks.Tricks }
                : null;
        }
        if (name.Equals(ThpsCreatePartsFile.FileName, StringComparison.OrdinalIgnoreCase))
        {
            return ThpsCreatePartsFile.Read(bytes) is { } parts
                ? new PsxGameRecordSource(path) { CreateParts = parts }
                : null;
        }
        if (name.Equals(Thps4PsxGapOverlay.FileName, StringComparison.OrdinalIgnoreCase))
        {
            var overlayGaps = Thps4PsxGapOverlay.Read(bytes);
            return overlayGaps.Count == 0 ? null : new PsxGameRecordSource(path) { Gaps = overlayGaps };
        }

        var levels = ThpsPsxLevelCatalog.ReadNames(bytes, includeSkaterDetails: true);
        var skaters = ThpsPsxSkaterTable.Read(bytes, out var skaterLayout);
        var cheats = SpiderManPsxCheats.Read(bytes);
        var movies = Thps3PsxMovies.Read(bytes);
        var text = ThpsPsxGameText.Read(bytes);
        var gaps = ThpsPsxGapTable.Read(bytes);
        if (levels.Count == 0 && skaters.Count == 0 && cheats.Count == 0 &&
            movies.Count == 0 && text.Count == 0 && gaps.Count == 0)
        {
            return null;
        }
        return new PsxGameRecordSource(path)
        {
            GameTitleKey = DetectTitleKey(bytes, name, skaterLayout, cheats.Count > 0),
            Levels = levels, Skaters = skaters, Cheats = cheats, Movies = movies, GameText = text, Gaps = gaps,
            Goals = levels.Count == 0 ? [] : ThpsPsxLevelGoals.Read(bytes)
        };
    }

    private static string? DetectTitleKey(ReadOnlySpan<byte> executable, string executableName,
        ThpsPsxSkaterLayout? skaterLayout, bool hasSpiderManCheats)
    {
        // The fixed level reader validates the executable's table and its original pointers regardless of filename.
        return ThpsPsxLevelCatalog.Rows(executable)?.ExecutableName switch
        {
            ThpsPsxLevelCatalog.Thps1ExecutableName => "GameData.Title.Thps1",
            ThpsPsxLevelCatalog.Thps2ExecutableName => "GameData.Title.Thps2",
            ThpsPsxLevelCatalog.Thps3ExecutableName => "GameData.Title.Thps3",
            ThpsPsxLevelCatalog.Thps4ExecutableName => "GameData.Title.Thps4",
            _ when skaterLayout is ThpsPsxSkaterLayout.Thps2Prototype or ThpsPsxSkaterLayout.Thps2Demo =>
                "GameData.Title.Thps2",
            _ when skaterLayout == ThpsPsxSkaterLayout.Thps1 => "GameData.Title.Thps1",
            _ when hasSpiderManCheats => executableName.ToUpperInvariant() switch
            {
                "SLUS_008.75" => "GameData.Title.SpiderMan",
                "SLUS_013.78" or "SLES_036.23" => "GameData.Title.SpiderMan2",
                _ => null
            },
            _ => null
        };
    }
}
