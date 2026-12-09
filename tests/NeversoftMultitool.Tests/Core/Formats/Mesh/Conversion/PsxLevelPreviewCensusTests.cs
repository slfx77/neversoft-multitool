// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The PS1 level census (level track, attack STEP 1): one TSV row per level of each final disc, written to
///     <c>TestOutput/level-census/</c>. It records what the native level view must draw and what refuses it today:
///     the node ranges per writer pass, sky layers and backdrop, the groups and what "all content" adds, the static
///     adapter's verdict for a still picture of the geometry alone (the tiles), for a still picture with the placed
///     objects (a level PNG) and for the interactive view, what the native level leaves out
///     (<see cref="PsxNativeSceneSubset" />), and the objects whose own faces fail the static profile. It gates the level
///     switch (L7-L9) and M1; it asserts only that levels were found. Each level is parsed as the app's row parses
///     it: with its build's engine profile and, for a THPS park, the park its executable's catalog names.
/// </summary>
public sealed class PsxLevelPreviewCensusTests(TestPaths paths)
{
    private static readonly string[] Builds =
    [
        "Apocalypse (1998-10-13, PSX - Final)",
        "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)",
        "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)",
        "Spider-Man (2000-9-1, PSX - Final)",
        "Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)"
    ];

    private static readonly string[] Columns =
    [
        "file", "revision", "nodes", "geometry", "bank", "items", "alt_sky", "traffic", "sky_ranges", "sky_layers",
        "backdrop", "groups", "all_content_nodes", "all_content_traffic", "still", "still_reason", "still_full",
        "still_full_reason", "view", "view_reason", "not_drawn", "objects", "objects_failing", "first_object_reason"
    ];

    [CorpusFact]
    public void WritesTheLevelCensus()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null || paths.TestOutputDir is null, "Sample builds are not available");
        var token = TestContext.Current.CancellationToken;
        var output = Path.Combine(paths.TestOutputDir!, "level-census");
        Directory.CreateDirectory(output);
        var levels = 0;
        foreach (var build in Builds)
        {
            var disc = Path.Combine(paths.SampleBuildsDir!, build, "CD");
            if (!Directory.Exists(disc))
            {
                continue;
            }
            var lines = new List<string> { string.Join('\t', Columns) };
            foreach (var path in Directory.EnumerateFiles(disc, "*.psx", SearchOption.TopDirectoryOnly)
                         .Order(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (!MeshCompanionResolver.TryResolvePsxLevelCompanions(new FileSystemAssetSource(path),
                        Path.GetFileName(path), out _))
                {
                    continue;
                }
                lines.Add(Row(path, token));
                levels++;
            }
            File.WriteAllLines(Path.Combine(output, Slug(build) + ".tsv"), lines);
        }
        Assert.True(levels > 0, "No PS1 level was found on any final disc.");
    }

    private static string Row(string path, CancellationToken token)
    {
        var name = Path.GetFileName(path);
        try
        {
            var level = Parse(path, true, null, token);
            var native = (PsxNativeSource)level.NativeSource!;
            var ranges = native.NodeMembership.Ranges;
            int Count(PsxNodePass pass) => ranges.Count(range => range.Pass == pass);
            var skyLayers = level.Meshes.SelectMany(static mesh => mesh.Primitives)
                .SelectMany(static primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>())
                .Select(static sky => sky.LayerIndex).Distinct().Count();
            var allContent = Parse(path, true,
                level.VisibilityGroups.ToDictionary(static group => group.Id, static _ => true), token);
            var allRanges = ((PsxNativeSource)allContent.NativeSource!).NodeMembership.Ranges;
            var (still, stillReason, _) = Verdict(Parse(path, false, null, token), true, token);
            var (stillFull, stillFullReason, _) = Verdict(level, true, token);
            var (view, viewReason, notDrawn) = Verdict(level, false, token);
            var objects = ranges.Where(static range => range.Pass != PsxNodePass.Traffic).ToArray();
            var failing = objects.Select(range => ObjectReason(range, native, token)).Where(static reason => reason is not null)
                .ToArray();
            return string.Join('\t',
                name, native.File.Version.ToString(CultureInfo.InvariantCulture), Number(level.Nodes.Count),
                Number(Count(PsxNodePass.Geometry)), Number(Count(PsxNodePass.ObjectBank)), Number(Count(PsxNodePass.Items)),
                Number(Count(PsxNodePass.AlternateSky)), Number(Count(PsxNodePass.Traffic)),
                Number(ranges.Count(static range => range.Kind == PsxNodeRangeKind.Sky)), Number(skyLayers),
                level.NativeMetadata.OfType<PsxSkyBackdropMetadata>().Any() ? "yes" : "no",
                Number(level.VisibilityGroups.Count), Number(allContent.Nodes.Count),
                Number(allRanges.Count(static range => range.Pass == PsxNodePass.Traffic)),
                still, stillReason, stillFull, stillFullReason, view, viewReason, Clean(string.Join("; ", notDrawn)),
                Number(objects.Length), Number(failing.Length),
                failing.FirstOrDefault() ?? string.Empty);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return name + "\terror: " + Clean(error.Message);
        }
    }

    private static ModelDocument Parse(string path, bool levelObjects, IReadOnlyDictionary<string, bool>? overrides,
        CancellationToken token)
    {
        var source = new FileSystemAssetSource(path);
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = Path.GetFileName(path),
            OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.Psx,
            PsxEngineProfile = PsxEngineProfileResolver.Resolve(source, token),
            ThpsPsxLevel = Park(path, token),
            IncludeLevelObjects = levelObjects,
            VisibilityOverrides = overrides,
            CancellationToken = token
        });
    }

    /// <summary>The park a THPS executable's catalog names for a loose level file, as the app's row takes it
    /// (ThpsPsxLevelRows.ApplySingle): the executable in the file's folder or, for a CD folder, the one above it.</summary>
    private static ThpsPsxLevelCatalog.Entry? Park(string path, CancellationToken token)
    {
        var directory = new FileInfo(path).Directory!;
        var executable = ThpsPsxLevelInstall.FindExecutable(directory.FullName) ??
            (string.Equals(directory.Name, "CD", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } parent
                ? ThpsPsxLevelInstall.FindExecutable(parent.FullName) : null);
        if (executable is null ||
            !ThpsPsxLevelCatalog.TryMatch(ThpsPsxLevelInstall.ReadCatalog(executable, token), Path.GetFileName(path),
                out var park))
        {
            return null;
        }
        return string.Equals(Path.GetFullPath(path),
            ThpsPsxLevelInstall.FindLoose(Path.GetDirectoryName(executable)!, park), StringComparison.OrdinalIgnoreCase)
            ? park : null;
    }

    /// <summary>The app's verdict for a level row: what the native level draws of it, through the static adapter.</summary>
    private static (string Verdict, string Reason, IReadOnlyList<string> NotDrawn) Verdict(ModelDocument document,
        bool stillFrame, CancellationToken token)
    {
        var native = (PsxNativeSource)document.NativeSource!;
        var subset = PsxNativeSceneSubset.Create(document, token);
        var drawn = subset.Document;
        string? reason;
        var admitted = native.File.Version switch
        {
            3 => PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(drawn, "census", out _, out reason, token, stillFrame),
            4 => PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(drawn, "census", out _, out reason, token, stillFrame),
            _ => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(drawn, "census", out _, out reason, token)
        };
        return admitted
            ? ("native", string.Empty, subset.NotDrawn)
            : ("refused", Clean(reason ?? string.Empty), subset.NotDrawn);
    }

    /// <summary>The object's own faces against the static profile, as the level subset will ask it (v6 needs the
    /// document's resolved textures and is left to the subset). Pulses and wibbles are taken as kept, as the packet
    /// adapter takes them before the surface admission decides whether they run.</summary>
    private static string? ObjectReason(PsxNodeRange range, PsxNativeSource native, CancellationToken token)
    {
        if (range.File.Version == 6)
        {
            return null;
        }
        var unlit = PsxEngineLight.ForStaticItems(range.File, native.EngineProfile) is null;
        return PsxPacketFaceAdmission.FirstReason(range.File, range.SourceMeshIndices, range.File.Version, true,
            unlit, new HashSet<uint>(), native.EngineProfile.SpriteExpansion, token) is { } reason
            ? Clean(reason)
            : null;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Clean(string text) => text.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    private static string Slug(string build) =>
        new(build.Select(static character => char.IsLetterOrDigit(character) ? char.ToLowerInvariant(character) : '-')
            .ToArray());
}
