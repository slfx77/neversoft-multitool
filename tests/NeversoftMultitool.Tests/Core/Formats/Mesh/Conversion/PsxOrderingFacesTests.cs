// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The ordering-table inputs the PS1 writer records beside the document: per triangle the face it draws, per face
///     the raw ordinal, four corners and bias, for every drawn face of a level.
/// </summary>
public sealed class PsxOrderingFacesTests(TestPaths paths)
{
    private static readonly PsxEngineProfile ThreeSlotBuild =
        new(null, false, OrderingTable: new PsxOrderingTable(true, true, true));

    /// <summary>
    ///     A triangle uses its three corners even when the disc stores 0 as its fourth index; the two triangles of a quad
    ///     share one face; a face that emitted nothing is not recorded.
    /// </summary>
    [Fact]
    public void ATriangleRepeatsItsThirdCornerAndAQuadIsOneFace()
    {
        var mesh = new PsxMesh
        {
            Vertices = [Vertex(0, 0, 0), Vertex(1, 0, 0), Vertex(0, 1, 0), Vertex(1, 1, 5)],
            Normals = [],
            Faces =
            [
                new PsxFace { Index0 = 1, Index1 = 2, Index2 = 3, Index3 = 0, Flags = 0x2000 },
                new PsxFace { Index0 = 0, Index1 = 1, Index2 = 2, Index3 = 3, IsQuad = true, Flags = 0x6000 },
                new PsxFace { Index0 = 0, Index1 = 0, Index2 = 0, Index3 = 0 }
            ]
        };
        var file = new PsxMeshFile
        {
            Version = 4, Objects = [new PsxMeshObject()], Meshes = [mesh], MeshNameHashes = [0], TextureHashes = []
        };
        var source = new PsxNativeSource(file, static _ => null, null);
        var document = ModelDocument.CreateNative("level", ModelSourceKind.Psx, source);
        var item = new PsxMeshObject { ThirdDepthBias = 2 };
        var recorder = PsxOrderingFaceRecorder.TryCreate(document, ThreeSlotBuild, file, mesh, item, false);
        Assert.NotNull(recorder);

        recorder.RecordFace(mesh.Faces[0], 0, 1);
        recorder.RecordFace(mesh.Faces[1], 1, 2);
        recorder.RecordFace(mesh.Faces[2], 2, 0);
        var primitive = new ModelPrimitive
        {
            Name = "p", Vertices = new ModelVertex[9], Indices = Enumerable.Range(0, 9).ToArray()
        };
        recorder.Attach(primitive);

        var faces = source.OrderingFaces.Find(primitive);
        Assert.NotNull(faces);
        Assert.Equal(new[] { 0, 1, 1 }, faces.TriangleFaces);
        Assert.Equal(new[] { 0, 1 }, faces.RawFaces);
        Assert.Equal(2 * PsxOrderingFaces.CornerValues, faces.Corners.Length);
        // Corners 1, 2, 3 and 3 again: never vertex 0, which the disc's fourth index names.
        Assert.Equal(new[] { 1f, 0, 0, 0, -1, 0, 1, -1, -5, 1, -1, -5 }, faces.Corners[..12]);
        Assert.Equal(new[] { 0f, 0, 0, 1, 0, 0, 0, -1, 0, 1, -1, -5 }, faces.Corners[12..]);
        Assert.Equal(new PsxFaceBias(PsxOrderingSlot.First, PsxOrderingBiasState.LevelGlobal, 0), faces.Biases[0]);
        Assert.Equal(new PsxFaceBias(PsxOrderingSlot.Third, PsxOrderingBiasState.Known, 64), faces.Biases[1]);
        Assert.Null(faces.DepthNotRead);

        // A node re-based on its centroid moves its corners with its vertices.
        var moved = new ModelMesh { Name = "m" };
        moved.Primitives.Add(primitive);
        source.OrderingFaces.Translate(moved, Vector3.UnitX);
        Assert.Equal(2f, source.OrderingFaces.Find(primitive)!.Corners[0]);

        // Each primitive starts afresh, and one that does not match its faces is refused.
        recorder.RecordFace(mesh.Faces[0], 0, 1);
        Assert.Throws<InvalidOperationException>(() => recorder.Attach(primitive));
        Assert.Null(PsxOrderingFaceRecorder.TryCreate(document, PsxEngineProfile.Unknown, file, mesh, item, false));
    }

    /// <summary>
    ///     A THPS2 final park and a Spider-Man final level parsed with their objects: every triangle of every object
    ///     and sky range has a recorded face with four corners and a bias resolved against the level's start commands
    ///     or named, and l1a1's triangles, most of which store 0 as the fourth index, repeat their third corner.
    /// </summary>
    [CorpusFact]
    public void EveryDrawnTriangleOfAFinalLevelHasOrderingData()
    {
        Check("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "skhan.psx");
        Check("Spider-Man (2000-9-1, PSX - Final)", "l1a1_g.psx");

        void Check(string build, string fileName)
        {
            var path = paths.FindSampleFile(build, fileName);
            Assert.SkipWhen(path is null, $"{build} {fileName} is not available.");
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = new FileSystemAssetSource(path),
                FileName = fileName,
                OutputStem = Path.GetFileNameWithoutExtension(fileName),
                SourceKind = ModelSourceKind.Psx,
                IncludeLevelObjects = true
            });
            var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
            var table = native.OrderingFaces;
            // Both are three-slot builds that clamp negative depth and read item bytes.
            Assert.Equal(new PsxOrderingTable(true, true, true), table.Table);
            Assert.NotSame(PsxOrderingBias.Unread, table.LevelBias);

            var triangles = 0;
            var lists = new HashSet<PsxOrderingList>();
            foreach (var range in native.NodeMembership.Ranges)
            {
                if (range.Kind is not (PsxNodeRangeKind.Object or PsxNodeRangeKind.Sky))
                {
                    continue;
                }

                lists.Add(PsxOrderingFaces.ListOf(range));
                var mesh = range.MeshIndex is { } meshIndex ? range.File.Meshes[meshIndex] : null;
                foreach (var primitive in Primitives(document, range))
                {
                    var faces = table.Find(primitive);
                    Assert.NotNull(faces);
                    Assert.Equal(primitive.TriangleCount, faces.TriangleFaces.Length);
                    Assert.Equal(faces.RawFaces.Length * PsxOrderingFaces.CornerValues, faces.Corners.Length);
                    Assert.Equal(faces.RawFaces.Length, faces.Biases.Length);
                    Assert.All(faces.TriangleFaces, face => Assert.InRange(face, 0, faces.RawFaces.Length - 1));
                    Assert.All(faces.Corners, value => Assert.True(float.IsFinite(value)));
                    for (var face = 0; face < faces.RawFaces.Length; face++)
                    {
                        Assert.NotEqual(PsxOrderingBiasState.LevelGlobal, table.Resolve(faces, face).State);
                        if (mesh is not null && SourceFace(mesh, faces.RawFaces[face]) is { IsQuad: false })
                        {
                            var corners = faces.Corners.AsSpan(face * PsxOrderingFaces.CornerValues + 6, 6);
                            Assert.True(corners[..3].SequenceEqual(corners[3..]));
                        }
                    }

                    triangles += primitive.TriangleCount;
                }
            }

            Assert.True(triangles > 0);
            Assert.Contains(PsxOrderingList.Environment, lists);
            if (fileName == "l1a1_g.psx")
            {
                Assert.Contains(PsxOrderingList.Sky, lists);
                Assert.Contains(native.File.Meshes.SelectMany(static mesh => mesh.Faces),
                    static face => face is { IsQuad: false, Index3: 0, Index2: not 0 });
            }
        }
    }

    private static PsxVertex Vertex(float x, float y, float z) => new() { X = x, Y = y, Z = z };

    private static IEnumerable<ModelPrimitive> Primitives(ModelDocument document, PsxNodeRange range) =>
        Enumerable.Range(range.FirstNode, range.EndNode - range.FirstNode)
            .Select(node => document.Nodes[node].MeshIndex)
            .OfType<int>()
            .SelectMany(mesh => document.Meshes[mesh].Primitives);

    /// <summary>The accepted face a raw ordinal names, or null when the ordinal is not an accepted face.</summary>
    private static PsxFace? SourceFace(PsxMesh mesh, int rawFace)
    {
        if (mesh.FaceReadInfos.Count <= mesh.Faces.Count)
        {
            return rawFace < mesh.Faces.Count ? mesh.Faces[rawFace] : null;
        }

        var accepted = mesh.FaceReadInfos.Where(static info => info.IsAccepted).ToList()
            .FindIndex(info => info.RawFaceIndex == rawFace);
        return accepted >= 0 ? mesh.Faces[accepted] : null;
    }
}
