// SPDX-License-Identifier: 0BSD
using System.Globalization;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Builds the N-Gage level route's face records for every registered region of the supplied N-Gage archive, as a
///     tile prepares them, checks the record rules, and writes a census of what the route draws, leaves out and refuses
///     (TestOutput/ngage-k10/census.tsv), with the colour-key census: bound CLUTs with repeated keys or black entries,
///     and the faces left out for each key doubt (<see cref="NgageClutKeys" />).
/// </summary>
public sealed class NgageLevelFacesCorpusTests(TestPaths paths)
{
    [CorpusFact]
    public void EveryRegisteredRegionGivesRecordsOrANamedRefusal()
    {
        var token = TestContext.Current.CancellationToken;
        var archive = NgageStartupFixture.Open(paths);
        using var fs = archive.FileSystem;
        var census = new StringBuilder(
            "region\tfaces\tps1\troute\tdrawn\tpolygon-quads\tuntextured\tsemi\tdouble-sided\tlone-halves\t" +
            "key-repeat-palettes\tkey-black-palettes\tkey-later-faces\tkey-black-ahead-faces\tkey-marked-faces\t" +
            "key-unread-faces\tsrc-untextured\tsrc-textured-r-ne-gb\tsrc-0x200\tsrc-0x1000\tsrc-0x2000\tsrc-0x4000\t" +
            "src-semi-abr0-3\n");
        var regions = 0;
        var drawnRegions = 0;
        foreach (var source in NgageLevelCatalog.ReadArchive(archive, token))
        {
            regions++;
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = source,
                FileName = source.EntryName,
                OutputStem = Path.GetFileNameWithoutExtension(source.EntryName),
                SourceKind = ModelSourceKind.Psx,
                IncludeLevelObjects = false,
                CancellationToken = token
            });
            var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
            Assert.Equal(4, native.File.Version);
            var faces = native.File.Meshes.SelectMany(static mesh => mesh.Faces).ToArray();
            var subset = PsxNativeSceneSubset.Create(document, token);
            string ps1 = "admitted", route = "-";
            NgageLevelFaces? records = null;
            if (PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(subset.Document, source.EntryName, out var scene,
                    out var reason, token, stillFrame: true))
            {
                records = NgageLevelFaces.TryCreate(subset.Document, scene, out reason, token);
                route = records is null ? reason! : "drawn";
                if (records is not null)
                {
                    CheckRecords(records, scene);
                    drawnRegions++;
                }
            }
            else
            {
                ps1 = reason!;
            }

            var counts = records?.Counts;
            var keys = records?.Keys;
            // Preserve the two resolved palette columns for historical TSV comparisons.
            var resolvedPaletteColumn = Number(keys.HasValue ? 0 : null);
            string[] columns =
            [
                source.EntryName, Number(faces.Length), ps1, route, Number(counts?.Drawn), Number(counts?.PolygonQuads),
                Number(counts?.Untextured), Number(counts?.SemiTransparent), Number(counts?.DoubleSided),
                Number(counts?.LoneQuadHalves), Number(keys?.RepeatedKeyPalettes), Number(keys?.BlackPalettes),
                Number(keys?.LaterKeyFaces), resolvedPaletteColumn, resolvedPaletteColumn,
                Number(keys?.UnreadFaces), Number(faces.Count(static face => !face.IsTextured)),
                Number(faces.Count(static face =>
                    face.IsTextured && !face.IsGouraud && (face.R != face.G || face.R != face.B))),
                Number(Flagged(faces, 0x0200)), Number(Flagged(faces, 0x1000)), Number(Flagged(faces, 0x2000)),
                Number(Flagged(faces, 0x4000)),
                string.Join('/', Enumerable.Range(0, 4).Select(rate =>
                    Number(faces.Count(face => face.IsSemiTransparent && face.BlendRate == rate))))
            ];
            census.Append(string.Join('\t', columns)).Append('\n');
        }

        if (paths.TestOutputDir is { } output)
        {
            var directory = Path.Combine(output, "ngage-k10");
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory, "census.tsv"), census.ToString());
        }

        Assert.Equal(22, regions);
        Assert.NotEqual(0, drawnRegions);
    }

    private static int Flagged(PsxFace[] faces, int flag) => faces.Count(face => (face.Flags & flag) != 0);

    private static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "";

    /// <summary>Checks each drawn primitive's records against the record rules.</summary>
    private static void CheckRecords(NgageLevelFaces records, Slfx77.Multitool.Core.Models.ModelDocument scene)
    {
        var words = records.Records;
        Assert.Equal(0, words.Length % NgageLevelFaces.RecordWords);
        var total = words.Length / NgageLevelFaces.RecordWords;
        for (var mesh = 0; mesh < scene.Meshes.Count; mesh++)
        {
            for (var primitive = 0; primitive < scene.Meshes[mesh].Primitives.Count; primitive++)
            {
                if (records.FirstRecord(mesh, primitive) is not { } first)
                {
                    continue;
                }

                var triangles = scene.Meshes[mesh].Primitives[primitive].Indices.Count / 3;
                Assert.True(first + triangles <= total);
                for (var triangle = 0; triangle < triangles; triangle++)
                {
                    var at = (first + triangle) * NgageLevelFaces.RecordWords;
                    var flags = words[at + 24];
                    var corners = words[at + 25];
                    var role = words[at + 26];
                    var textured = (flags & NgageLevelFaces.TexturedFlag) != 0;
                    var gouraud = (flags & NgageLevelFaces.GouraudFlag) != 0;
                    Assert.Contains(corners, new uint[] { 3, 4 });
                    Assert.Equal(corners == 4, role is PsxPacketQuadTable.QuadFirst or PsxPacketQuadTable.QuadSecond);
                    Assert.Equal(textured && corners == 4, (flags & NgageLevelFaces.PolygonFlag) != 0);
                    Assert.Equal(textured && !gouraud, (flags & NgageLevelFaces.FlatUvFlag) != 0);
                    for (var corner = 0; corner < 4; corner++)
                    {
                        var rgb = words[at + 20 + corner];
                        // R alone on a textured or flat face; corner v0's G and B cleared on any other but a lone half.
                        if (textured || !gouraud || (corner == 1 && role != PsxPacketQuadTable.QuadAlone))
                        {
                            Assert.Equal(0u, rgb & 0xFFFF00);
                        }
                    }

                    if (role == PsxPacketQuadTable.QuadSecond)
                    {
                        var previous = at - NgageLevelFaces.RecordWords;
                        Assert.Equal(words.AsSpan(previous, 26).ToArray(), words.AsSpan(at, 26).ToArray());
                        Assert.Equal((uint)PsxPacketQuadTable.QuadFirst, words[previous + 26]);
                    }
                }
            }
        }
    }
}
