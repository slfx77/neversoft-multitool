// SPDX-License-Identifier: 0BSD
using System.Globalization;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The PS1 level census (level track, attack STEP 1): one TSV row per level of each final disc, written to
///     <c>TestOutput/level-census/</c>. It records what the native level view must draw and what refuses it today:
///     the node ranges per writer pass, sky layers and backdrop, the groups and what "all content" adds, the static
///     adapter's verdict for a still picture and for the interactive view, and the objects whose own faces fail the
///     static profile. It gates the level switch (L7-L9) and M1; it asserts only that levels were found.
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
        "backdrop", "groups", "all_content_nodes", "all_content_traffic", "still", "still_reason", "view",
        "view_reason", "objects", "objects_failing", "first_object_reason"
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
            var level = Parse(path, true, null);
            var native = (PsxNativeSource)level.NativeSource!;
            var ranges = native.NodeMembership.Ranges;
            int Count(PsxNodePass pass) => ranges.Count(range => range.Pass == pass);
            var skyLayers = level.Meshes.SelectMany(static mesh => mesh.Primitives)
                .SelectMany(static primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>())
                .Select(static sky => sky.LayerIndex).Distinct().Count();
            var allContent = Parse(path, true, level.VisibilityGroups.ToDictionary(static group => group.Id, static _ => true));
            var allRanges = ((PsxNativeSource)allContent.NativeSource!).NodeMembership.Ranges;
            var (still, stillReason) = Verdict(Parse(path, false, null), true, token);
            var (view, viewReason) = Verdict(level, false, token);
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
                still, stillReason, view, viewReason, Number(objects.Length), Number(failing.Length),
                failing.FirstOrDefault() ?? string.Empty);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return name + "\terror: " + Clean(error.Message);
        }
    }

    private static ModelDocument Parse(string path, bool levelObjects, IReadOnlyDictionary<string, bool>? overrides) =>
        new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = levelObjects,
            VisibilityOverrides = overrides
        });

    private static (string Verdict, string Reason) Verdict(ModelDocument document, bool stillFrame,
        CancellationToken token)
    {
        var native = (PsxNativeSource)document.NativeSource!;
        string? reason;
        var admitted = native.File.Version switch
        {
            3 => PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, "census", out _, out reason, token, stillFrame),
            4 => PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, "census", out _, out reason, token, stillFrame),
            _ => PsxV6StaticSceneAdapter.TryAdaptForNativePreview(document, "census", out _, out reason, token)
        };
        return admitted ? ("native", string.Empty) : ("refused", Clean(reason ?? string.Empty));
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
