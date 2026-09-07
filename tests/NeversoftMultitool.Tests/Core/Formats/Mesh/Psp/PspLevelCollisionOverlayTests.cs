using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psp;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspLevelCollisionOverlayTests(TestPaths paths)
{
    private const string RemixBuild =
        "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string Project8FinalBuild =
        "Tony Hawk's Project 8 (2006-10-14, PSP - Final)";
    private const string Project8Rev1Build =
        "Tony Hawk's Project 8 (2007-2-16, PSP - Rev1)";

    [CorpusFact]
    public void RemixAp_ExactCompanionIsOptInAndPreservesAuthoredSkyComposition()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var levelPath = paths.FindSampleFile(RemixBuild, "ap.psp_level");
        Assert.SkipWhen(levelPath == null, "THUG2 Remix ap PSP level not available");

        var source = new FileSystemAssetSource(levelPath!);
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            source, source.EntryName, ModelSourceKind.XbxScene));

        var plain = Parse(levelPath!, includeCollisionOverlay: false);
        var overlaid = Parse(levelPath!, includeCollisionOverlay: true);

        Assert.Empty(plain.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        var overlay = Assert.Single(
            overlaid.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.True(string.Equals(
            "ap.col.ps2", overlay.CompanionName, StringComparison.OrdinalIgnoreCase));
        Assert.True(overlay.ObjectCount > 0);
        Assert.True(overlay.TriangleCount > 0);
        Assert.Equal(plain.TriangleCount + overlay.TriangleCount, overlaid.TriangleCount);

        var plainComposition = Assert.Single(
            plain.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        var overlaidComposition = Assert.Single(
            overlaid.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        Assert.Equal(plainComposition, overlaidComposition);
        Assert.NotNull(plainComposition.SkySceneName);
        Assert.Equal(SkyTriangleCount(plain), SkyTriangleCount(overlaid));
        Assert.True(SkyTriangleCount(overlaid) > 0);

        var material = Assert.Single(overlaid.Materials,
            static candidate => candidate.Name == "collision_overlay");
        Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
        Assert.True(material.DoubleSided);
        Assert.True(material.Unlit);

        // Both readers already emit this coordinate basis. An extra axis swap would
        // move most of AP's collision out of its render world (the audit found only
        // 13,021 vertices inside after such a swap, versus 51,797 as stored).
        var level = PspLevelFile.Parse(source.ReadBytes());
        var collision = ColFile.Parse(source.TryReadCompanion("ap.col.ps2")!);
        var renderVertices = level.Scene.Sectors
            .SelectMany(static sector => sector.Meshes)
            .SelectMany(static mesh => mesh.Vertices)
            .Select(static vertex => vertex.Position)
            .ToArray();
        var renderMin = new Vector3(
            renderVertices.Min(static vertex => vertex.X),
            renderVertices.Min(static vertex => vertex.Y),
            renderVertices.Min(static vertex => vertex.Z));
        var renderMax = new Vector3(
            renderVertices.Max(static vertex => vertex.X),
            renderVertices.Max(static vertex => vertex.Y),
            renderVertices.Max(static vertex => vertex.Z));
        var collisionVertices = collision.Objects
            .SelectMany(static obj => obj.Vertices)
            .ToArray();
        var inside = collisionVertices.Count(vertex =>
            vertex.X >= renderMin.X && vertex.X <= renderMax.X &&
            vertex.Y >= renderMin.Y && vertex.Y <= renderMax.Y &&
            vertex.Z >= renderMin.Z && vertex.Z <= renderMax.Z);
        Assert.Equal(51_827, collisionVertices.Length);
        Assert.Equal(51_797, inside);
    }

    [CorpusFact]
    public void Remix_All80LevelContainersOwnRenderableSameStemCollision()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var levelPaths = paths.FindSampleFiles(RemixBuild, "*.psp_level")
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(80, levelPaths.Length);

        long vertices = 0;
        long faces = 0;
        long validFaces = 0;
        long nondegenerateFaces = 0;
        foreach (var levelPath in levelPaths)
        {
            var source = new FileSystemAssetSource(levelPath);
            Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
                source, source.EntryName, ModelSourceKind.XbxScene), levelPath);

            var companionName = Assert.Single(CollisionOverlayResolver.CandidateNamesFor(
                source.EntryName, ModelSourceKind.XbxScene));
            var bytes = source.TryReadCompanion(companionName);
            Assert.NotNull(bytes);
            var collision = ColFile.Parse(bytes!);
            foreach (var obj in collision.Objects)
            {
                vertices += obj.Vertices.Length;
                faces += obj.Faces.Length;
                foreach (var face in obj.Faces)
                {
                    if ((uint)face.V0 >= (uint)obj.Vertices.Length
                        || (uint)face.V1 >= (uint)obj.Vertices.Length
                        || (uint)face.V2 >= (uint)obj.Vertices.Length)
                    {
                        continue;
                    }

                    validFaces++;
                    if (!ModelDocumentGeometryAdapter.IsDegenerate(
                            obj.Vertices[face.V0],
                            obj.Vertices[face.V1],
                            obj.Vertices[face.V2]))
                    {
                        nondegenerateFaces++;
                    }
                }
            }
        }

        Assert.Equal(1_426_087, vertices);
        Assert.Equal(1_203_984, faces);
        Assert.Equal(faces, validFaces);
        Assert.Equal(1_200_479, nondegenerateFaces);
    }

    [CorpusTheory]
    [InlineData(Project8FinalBuild)]
    [InlineData(Project8Rev1Build)]
    public void Project8Zdj_ExactPakCollisionIsOptInAndPreservesSkyComposition(string build)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var levelPath = paths.FindSampleFile(build, "z_dj.psp_level");
        Assert.SkipWhen(levelPath == null, $"{build} z_dj PSP level not available");

        var source = new FileSystemAssetSource(levelPath!);
        Assert.False(File.Exists(Path.Combine(
            Path.GetDirectoryName(levelPath!)!, "z_dj.col.ps2")));
        Assert.True(File.Exists(Path.Combine(
            Path.GetDirectoryName(levelPath!)!, "z_dj.pak.psp")));
        Assert.True(CollisionOverlayResolver.HasSupportedCompanion(
            source,
            source.EntryName,
            ModelSourceKind.XbxScene,
            TestContext.Current.CancellationToken));

        var plain = Parse(levelPath!, includeCollisionOverlay: false);
        var overlaid = Parse(levelPath!, includeCollisionOverlay: true);
        var overlay = Assert.Single(
            overlaid.NativeMetadata.OfType<CollisionOverlayRenderMetadata>());
        Assert.StartsWith("z_dj.pak.psp::", overlay.CompanionName,
            StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(".col", overlay.CompanionName,
            StringComparison.OrdinalIgnoreCase);
        Assert.True(overlay.ObjectCount > 0);
        Assert.True(overlay.TriangleCount > 0);
        Assert.Equal(plain.TriangleCount + overlay.TriangleCount, overlaid.TriangleCount);

        var plainComposition = Assert.Single(
            plain.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        var overlaidComposition = Assert.Single(
            overlaid.NativeMetadata.OfType<PspLevelCompositionMetadata>());
        Assert.Equal(plainComposition, overlaidComposition);
        Assert.Equal("project_8", overlaidComposition.Game);
        Assert.NotNull(overlaidComposition.SkySceneName);
        Assert.Equal(SkyTriangleCount(plain), SkyTriangleCount(overlaid));
        Assert.True(SkyTriangleCount(overlaid) > 0);

        var material = Assert.Single(overlaid.Materials,
            static candidate => candidate.Name == "collision_overlay");
        Assert.Equal(ModelAlphaMode.Blend, material.AlphaMode);
        Assert.True(material.DoubleSided);
        Assert.True(material.Unlit);

        var (glb, triangles) = ModelExportService.BuildGlbBytes(overlaid);
        Assert.NotNull(glb);
        Assert.Equal(overlaid.TriangleCount, triangles);
        Assert.Equal("glTF", System.Text.Encoding.ASCII.GetString(glb, 0, 4));
    }

    [CorpusTheory]
    [InlineData(Project8FinalBuild, 19_269, 908_068, 752_283, 750_571)]
    [InlineData(Project8Rev1Build, 19_271, 908_084, 752_307, 750_595)]
    public void Project8Corpus_Only40ManifestOwnersSelectStrictV10PakCollision(
        string build,
        int expectedObjects,
        int expectedVertices,
        int expectedFaces,
        int expectedNondegenerateFaces)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var cancellationToken = TestContext.Current.CancellationToken;
        var levelPaths = paths.FindSampleFiles(build, "*.psp_level")
            .OrderBy(static path => path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(294, levelPaths.Length);

        var owners = new List<(string Path, PspLevelCompositionManifest.Resolved Composition)>();
        foreach (var levelPath in levelPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (PspLevelCompositionManifest.TryResolve(
                    levelPath, out var composition, cancellationToken)
                && composition?.Game == PspLevelCompositionManifest.Game.Project8)
            {
                owners.Add((levelPath, composition));
            }
        }

        Assert.Equal(40, owners.Count);
        Assert.Equal(20, owners.Count(static owner => owner.Composition.IsNetworkVariant));
        var ownerPaths = owners
            .Select(static owner => Path.GetFullPath(owner.Path))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var rejected = 0;
        foreach (var levelPath in levelPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = new FileSystemAssetSource(levelPath);
            var supported = CollisionOverlayResolver.HasSupportedCompanion(
                source,
                source.EntryName,
                ModelSourceKind.XbxScene,
                cancellationToken);
            if (ownerPaths.Contains(Path.GetFullPath(levelPath)))
                Assert.True(supported, levelPath);
            else
            {
                Assert.False(supported, levelPath);
                rejected++;
            }
        }

        Assert.Equal(254, rejected);

        var typedCollisionEntries = 0;
        var renderableEntries = 0;
        var authoredEmptyEntries = 0;
        long objects = 0;
        long vertices = 0;
        long faces = 0;
        long validFaces = 0;
        long nondegenerateFaces = 0;
        foreach (var (levelPath, _) in owners)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sceneStem = Path.GetFileName(levelPath)[..^PspLevelFile.Suffix.Length];
            var packagePath = Path.Combine(
                Path.GetDirectoryName(levelPath)!, sceneStem + ".pak.psp");
            Assert.True(File.Exists(packagePath), packagePath);

            var typed = PakArchive.GetTypedEntries(packagePath)
                .Where(static entry => entry.TypeHash == 0x72A6D78C)
                .ToArray();
            typedCollisionEntries += typed.Length;
            using var package = ArchiveFileSystem.TryOpen(packagePath);
            Assert.NotNull(package);
            Assert.Equal(ArchiveAssetType.Pak, package!.Type);

            var packageRenderable = 0;
            foreach (var (_, entry) in typed)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var data = package.ReadEntry(entry);
                cancellationToken.ThrowIfCancellationRequested();
                Assert.True(data.Length >= sizeof(int));
                Assert.Equal(10, System.Buffers.Binary.BinaryPrimitives
                    .ReadInt32LittleEndian(data));
                var collision = ColFile.Parse(data);
                Assert.Equal(10, collision.Version);

                if (collision.TotalVertices == 0 && collision.TotalTriangles == 0)
                {
                    authoredEmptyEntries++;
                    continue;
                }

                packageRenderable++;
                renderableEntries++;
                objects += collision.Objects.Length;
                vertices += collision.TotalVertices;
                faces += collision.TotalTriangles;
                foreach (var obj in collision.Objects)
                {
                    foreach (var face in obj.Faces)
                    {
                        if ((uint)face.V0 >= (uint)obj.Vertices.Length
                            || (uint)face.V1 >= (uint)obj.Vertices.Length
                            || (uint)face.V2 >= (uint)obj.Vertices.Length)
                        {
                            continue;
                        }

                        validFaces++;
                        if (!ModelDocumentGeometryAdapter.IsDegenerate(
                                obj.Vertices[face.V0],
                                obj.Vertices[face.V1],
                                obj.Vertices[face.V2]))
                        {
                            nondegenerateFaces++;
                        }
                    }
                }
            }

            Assert.Equal(1, packageRenderable);
        }

        Assert.Equal(45, typedCollisionEntries);
        Assert.Equal(40, renderableEntries);
        Assert.Equal(5, authoredEmptyEntries);
        Assert.Equal(expectedObjects, objects);
        Assert.Equal(expectedVertices, vertices);
        Assert.Equal(expectedFaces, faces);
        Assert.Equal(expectedFaces, validFaces);
        Assert.Equal(expectedNondegenerateFaces, nondegenerateFaces);
    }

    private static ModelDocument Parse(string path, bool includeCollisionOverlay)
    {
        var source = new FileSystemAssetSource(path);
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.XbxScene,
            IncludeCollisionOverlay = includeCollisionOverlay,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private static int SkyTriangleCount(ModelDocument document) =>
        document.Meshes
            .Where(static mesh => mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
            .SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.TriangleCount);
}
