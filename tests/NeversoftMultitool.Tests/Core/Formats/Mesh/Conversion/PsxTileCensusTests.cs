// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The PS1 tile census: one TSV row per <c>.psx</c> file of each PS1 final, written to <c>TestOutput/tile-census/</c>.
///     A row takes the file the way the Models tile does (the source observed for the tile key, a still frame, a figure in
///     its still pose, a level without its placed objects) and the way the viewer does (the file's own source, placed
///     objects included), and records which route each reaches and the verdict and reason the route gives. A level is
///     also taken as a tile with its placed objects and sky, which is what the level tile is to show. It asserts that
///     every file the viewer parses also parses for its tile: before December 9, 2026 the trigger-library header check
///     failed the tile's observed source, and 247 files on these seven discs had no tile.
/// </summary>
public sealed class PsxTileCensusTests(TestPaths paths)
{
    private static readonly string[] Builds =
    [
        "Spider-Man (2000-9-1, PSX - Final)",
        "Apocalypse (1998-10-13, PSX - Final)",
        "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)",
        "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)",
        "Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)",
        "Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)",
        "Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)"
    ];

    private static readonly string[] Columns =
    [
        "file", "revision", "objects", "meshes", "kind", "route", "tile", "tile_reason", "tile_textures",
        "level_tile", "level_tile_reason", "level_tile_textures", "view", "view_reason", "view_textures"
    ];

    [CorpusFact]
    public void WritesTheTileCensus()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null || paths.TestOutputDir is null, "Sample builds are not available");
        var token = TestContext.Current.CancellationToken;
        var output = Path.Combine(paths.TestOutputDir!, "tile-census");
        Directory.CreateDirectory(output);
        var files = 0;
        var failures = new List<string>();
        foreach (var build in Builds)
        {
            var root = Path.Combine(paths.SampleBuildsDir!, build);
            if (!Directory.Exists(root))
            {
                continue;
            }
            var lines = new List<string> { string.Join('\t', Columns) };
            foreach (var path in Directory.EnumerateFiles(root, "*.psx", SearchOption.AllDirectories)
                         .Order(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                lines.Add(Row(root, path, token));
                files++;
            }
            File.WriteAllLines(Path.Combine(output, Slug(build) + ".tsv"), lines);
            failures.AddRange(lines.Skip(1)
                .Select(static line => line.Split('\t'))
                .Where(static fields => fields.Length == Columns.Length)
                .Select(Failure)
                .OfType<string>()
                .Select(failure => build + ": " + failure));
        }
        Assert.True(files > 0, "No PS1 file was found on any final disc.");
        Assert.True(failures.Count == 0, "Tiles fall short of the viewer:\n" + string.Join('\n', failures));
    }

    private static string Row(string root, string path, CancellationToken token)
    {
        var name = Path.GetRelativePath(root, path);
        PsxMeshFile? file;
        try
        {
            file = PsxMeshFile.Parse(File.ReadAllBytes(path));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return name + "\t\t\t\tunreadable\t\terror\t" + Clean(error.Message);
        }
        if (file is null)
        {
            // The Models scan lists no row for it.
            return name + "\t\t\t\tnot-a-model";
        }
        var super = PsxMeshSemantics.DrawsAsSuper(file);
        var level = !super && MeshCompanionResolver.TryResolvePsxLevelCompanions(new FileSystemAssetSource(path),
            Path.GetFileName(path), out _);
        var kind = file.Meshes.Count == 0 ? "texture-only" : KindOf(super, level);
        var skaterBank = super ? PsxSkaterSelectPose.GetBankFileName(Path.GetFileName(path)) : null;
        var route = super ? RouteOf(skaterBank) : "static";
        var (tile, tileReason, tileTextures) = Take(path, true, false, super, level, skaterBank, token);
        var (levelTile, levelTileReason, levelTileTextures) = level
            ? Take(path, true, true, super, level, skaterBank, token)
            : (string.Empty, string.Empty, string.Empty);
        var (view, viewReason, viewTextures) = Take(path, false, true, super, level, skaterBank, token);
        return string.Join('\t', name, Number(file.Version), Number(file.Objects.Count), Number(file.Meshes.Count), kind,
            route, tile, tileReason, tileTextures, levelTile, levelTileReason, levelTileTextures, view, viewReason,
            viewTextures);
    }

    /// <summary>
    ///     What a row's tile lacks against its view: a tile that cannot parse what the viewer parses, or, for a static
    ///     file and for a level with its placed objects, fewer textures than the viewer binds. A figure's tile is its
    ///     still pose, which leaves undrawn parts' textures out, so it is not compared.
    /// </summary>
    /// <param name="fields">The row's fields, one per column.</param>
    /// <returns>The shortfall, or null.</returns>
    private static string? Failure(string[] fields)
    {
        var (file, kind, tile, view, viewTextures) = (fields[0], fields[4], fields[6], fields[12], fields[14]);
        if (tile == "parse-error" && view != "parse-error")
        {
            return file + ": " + fields[7];
        }
        var (tileVerdict, tileTextures) = kind == "level" ? (fields[9], fields[11]) : (tile, fields[8]);
        return kind is "static" or "level" && tileVerdict == "native" && view == "native" && tileTextures != viewTextures
            ? file + ": the tile binds " + tileTextures + " textures, the view " + viewTextures
            : null;
    }

    /// <summary>Parses the file as the tile (observed source, still frame) or the viewer does and adapts it.</summary>
    private static (string Verdict, string Reason, string Textures) Take(string path, bool tile, bool levelObjects,
        bool super, bool level, string? skaterBank, CancellationToken token)
    {
        var fileSource = new FileSystemAssetSource(path);
        using var observed = tile ? new MeshThumbnailIdentitySource(fileSource, token) : null;
        ModelDocument document;
        try
        {
            document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = (AssetSource?)observed ?? fileSource,
                FileName = Path.GetFileName(path),
                OutputStem = Path.GetFileNameWithoutExtension(path),
                SourceKind = ModelSourceKind.Psx,
                // The row's own source resolves the executable, as the app does for a tile too.
                PsxEngineProfile = PsxEngineProfileResolver.Resolve(fileSource, token),
                PsxStillPose = tile && super,
                IncludeLevelObjects = levelObjects,
                CancellationToken = token
            });
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return ("parse-error", Clean(error.Message), string.Empty);
        }
        var textures = Number(document.Textures.Count);
        try
        {
            var (admitted, reason) = Adapt(document, Path.GetFileName(path), tile, super, level, skaterBank, token);
            return (admitted ? "native" : "refused", Clean(reason ?? string.Empty), textures);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return ("adapt-error", Clean(error.GetType().Name + ": " + error.Message), textures);
        }
    }

    /// <summary>The route MeshNativePreviewPreparation.Prepare takes for a PS1 row: skater, figure at rest, or the
    /// static packet adapter, a level through the native subset.</summary>
    private static (bool Admitted, string? Reason) Adapt(ModelDocument document, string fileName, bool stillFrame,
        bool super, bool level, string? skaterBank, CancellationToken token)
    {
        string? reason = null;
        if (super)
        {
            if (skaterBank is not null &&
                PsxSkaterSceneAdapter.TryAdapt(document, "census", out _, out reason, token))
            {
                return (true, null);
            }
            var rest = PsxCharacterSceneAdapter.TryAdaptRest(document, "census", fileName, out _,
                out var restReason, token);
            return (rest, restReason ?? reason);
        }
        if (document.NativeSource is not PsxNativeSource native)
        {
            return (false, "The parse carried no PS1 source.");
        }
        var drawn = level ? PsxNativeSceneSubset.Create(document, token).Document : document;
        var admitted = native.File.Version switch
        {
            3 => PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(drawn, "census", out _, out reason, token, stillFrame),
            4 => PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(drawn, "census", out _, out reason, token, stillFrame),
            _ => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(drawn, "census", out _, out reason, token)
        };
        return (admitted, reason);
    }

    private static string KindOf(bool super, bool level) => super ? "super" : LevelOrStatic(level);

    private static string LevelOrStatic(bool level) => level ? "level" : "static";

    private static string RouteOf(string? skaterBank) => skaterBank is null ? "rest" : "skater";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Clean(string text) => text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    private static string Slug(string build) =>
        new(build.Select(static character => char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-')
            .ToArray());
}
