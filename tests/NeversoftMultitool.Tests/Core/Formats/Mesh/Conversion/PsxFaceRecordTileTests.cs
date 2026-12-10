// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     PS1 tiles the December 9, 2026 census refused for what a face record holds, taken as the census takes them (the
///     tile: observed source, still frame or still pose, no placed objects; the view: the file itself with them).
///     THPS1 skvans_t stores command byte zero, which the tag writer's OR turns into the command its flags select;
///     Apocalypse croc holds a stitch reference without a source that no face uses. Apocalypse int_2's lit faces and
///     Spider-Man 2 gencover's invisible faces stay refused, each with a reason that says what is missing.
/// </summary>
public sealed class PsxFaceRecordTileTests(TestPaths paths) : IDisposable
{
    private const string Apocalypse = "Apocalypse (1998-10-13, PSX - Final)";
    private const string SpiderMan2 = "Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)";
    private const string Thps1 = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";

    private const string MissingImage =
        "A textured PS1 face's image is in neither its file nor a texture library its level loads.";

    private const string ApocalypseLitFace =
        "Apocalypse's lighting of a face with bit 0x0004 reads a light buffer its renderer fills only for items it " +
        "flags lit, and which light this item's face reads there is not known.";

    private const string InvisibleFigure =
        "Every face of this figure is stored invisible (bit 0x80 without 0x40), so the game draws none of it " +
        "unless the object that owns it forces its faces visible.";

    /// <summary>The tiles' observed sources, kept open while a test adapts what was parsed from them.</summary>
    private readonly List<IDisposable> observedSources = [];

    public void Dispose()
    {
        foreach (var source in observedSources)
        {
            source.Dispose();
        }
    }

    /// <summary>
    ///     Croc's mesh 9 holds vertex 55, a stitch reference to source 51 of the file's 46, which no face of the mesh
    ///     uses; the game copies a stale slot for it and draws nothing with it, so the figure is drawn at rest.
    /// </summary>
    /// <param name="tile">Whether the file is taken as its tile takes it rather than as the viewer does.</param>
    [CorpusTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void CrocDrawsAtRestThoughOneUnusedStitchHasNoSource(bool tile)
    {
        var document = Parse(Apocalypse, "croc.psx", tile, super: true);
        var file = Assert.IsType<PsxNativeSource>(document.NativeSource).File;
        Assert.True(PsxMeshSemantics.DrawsAsSuper(file));
        Assert.Equal(1, file.Meshes[9].StitchFailureCount);
        Assert.Equal(1, file.Meshes.Sum(static mesh => mesh.StitchFailureCount));
        Assert.All(file.Meshes, mesh => Assert.False(PsxCharacterSceneAdapter.DrawsAnUnresolvedStitch(file, mesh)));

        var admitted = PsxCharacterSceneAdapter.TryAdaptRest(document, "tile", "croc.psx", out var scene,
            out var reason, TestContext.Current.CancellationToken);

        Assert.True(admitted, reason);
        Assert.NotNull(scene);
    }

    /// <summary>
    ///     Every face record of gencover's five meshes is invisible after the loader's rewrite (flags 0x80 and 0x10A3),
    ///     so the parse emits no primitive; the figure and clip routes say so.
    /// </summary>
    /// <param name="tile">Whether the file is taken as its tile takes it rather than as the viewer does.</param>
    [CorpusTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void GencoverSaysEveryFaceIsStoredInvisible(bool tile)
    {
        var document = Parse(SpiderMan2, "gencover.psx", tile, super: true);
        var file = Assert.IsType<PsxNativeSource>(document.NativeSource).File;
        Assert.True(PsxCharacterSceneAdapter.DrawsNoFace(file));
        var token = TestContext.Current.CancellationToken;

        Assert.False(PsxCharacterSceneAdapter.TryAdaptRest(document, "tile", "gencover.psx", out _,
            out var reason, token));
        Assert.Equal(InvisibleFigure, reason);
        Assert.False(PsxCharacterClipAdmission.TryAdaptClips(document, "view", "gencover.psx", out _, out _,
            out var clipReason, token));
        Assert.Equal(InvisibleFigure, clipReason);
    }

    /// <summary>
    ///     Apocalypse has no default rig, and the light its renderer gives a face with bit 0x0004 depends on the item
    ///     that draws it, so int_2 stays refused with a reason that names that.
    /// </summary>
    /// <param name="tile">Whether the file is taken as its tile takes it rather than as the viewer does.</param>
    [CorpusTheory]
    [InlineData(true)]
    [InlineData(false)]
    public void Int2SaysWhichLightItsLitFacesLack(bool tile)
    {
        var document = Parse(Apocalypse, "int_2.psx", tile, super: false);
        var file = Assert.IsType<PsxNativeSource>(document.NativeSource).File;
        Assert.Equal(PsxMeshFormatRevision.ApocalypseV3, file.FormatRevision);

        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, "tile", out _, out var reason,
            TestContext.Current.CancellationToken, tile));
        Assert.Equal(ApocalypseLitFace, reason);
    }

    /// <summary>
    ///     skvans_t's 149 flat textured faces store command byte zero, which THPS1's tag writer ORs into 0x2C; the
    ///     packet check now passes them, and the tile says what it truly lacks: four of the file's ten checksums, the
    ///     first mesh's EE23B74A among them, are on no file of the disc.
    /// </summary>
    [CorpusFact]
    public void SkvansTDrawsItsZeroCommandBytesAndSaysItsImagesAreMissing()
    {
        var document = Parse(Thps1, "skvans_t.psx", tile: true, super: false);
        var file = Assert.IsType<PsxNativeSource>(document.NativeSource).File;
        var faces = file.Meshes.SelectMany(static mesh => mesh.Faces).ToArray();
        Assert.Equal(149, faces.Length);
        Assert.All(faces, face =>
        {
            Assert.Equal((byte)0, face.Mode);
            Assert.True(PsxV3PacketAttributes.HasSupportedSourcePacket(face, file.GouraudPalette));
        });

        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, "tile", out _, out var reason,
            TestContext.Current.CancellationToken, true));
        Assert.Equal(MissingImage, reason);
    }

    /// <summary>A stitch reference without a source refuses a mesh only where one of its drawn faces uses it.</summary>
    [Fact]
    public void AStitchWithoutASourceRefusesOnlyWhereADrawnFaceUsesIt()
    {
        var source = new PsxAttachmentVertex
        {
            AttachmentIndex = 0,
            MeshIndex = 0,
            VertexIndex = 0,
            LocalPosition = Vector3.Zero,
            ObjectIndex = 0,
            WorldPosition = Vector3.Zero
        };
        List<PsxVertex> vertices =
        [
            new() { Type = PsxMeshSemantics.StitchSourceType },
            new() { X = 1 },
            new() { Type = PsxMeshSemantics.StitchedReferenceType, RawY = 0 },
            new() { Type = PsxMeshSemantics.StitchedReferenceType, RawY = 5 }
        ];
        var unused = StitchedMesh(vertices, Triangle(0, 1, 2));
        var used = StitchedMesh(vertices, Triangle(0, 1, 2), Triangle(1, 2, 3));
        var file = FileOf([unused, used], new Dictionary<uint, PsxAttachmentVertex> { [0] = source });

        Assert.False(PsxCharacterSceneAdapter.DrawsAnUnresolvedStitch(file, unused));
        Assert.True(PsxCharacterSceneAdapter.DrawsAnUnresolvedStitch(file, used));
    }

    /// <summary>
    ///     A file draws no face when it has face records and the loader's rewrite leaves every one invisible.
    /// </summary>
    [Fact]
    public void AFileDrawsNoFaceOnlyWhenEveryRecordIsInvisible()
    {
        List<PsxVertex> vertices = [new(), new() { X = 1 }, new() { Y = 1 }];
        // 0x00A3 and 0x0080 lose bit 0x80 to the rewrite and keep neither draw bit; 0x0023 gains it.
        var invisible = RecordedMesh(vertices, [], [Triangle(0, 1, 2), Triangle(0, 2, 1)], 0x00A3, 0x0080);
        var visible = RecordedMesh(vertices, [Triangle(0, 1, 2)], [], 0x0023);
        var empty = RecordedMesh(vertices, [], []);

        Assert.True(PsxCharacterSceneAdapter.DrawsNoFace(FileOf([invisible], null)));
        Assert.False(PsxCharacterSceneAdapter.DrawsNoFace(FileOf([invisible, visible], null)));
        Assert.False(PsxCharacterSceneAdapter.DrawsNoFace(FileOf([empty], null)));
    }

    /// <summary>Parses the file as its tile or the viewer does.</summary>
    private ModelDocument Parse(string build, string fileName, bool tile, bool super)
    {
        var found = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(found is null, $"{fileName} from {build} is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var fileSource = new FileSystemAssetSource(found!);
        var observed = tile ? new MeshThumbnailIdentitySource(fileSource, token) : null;
        if (observed is not null)
        {
            observedSources.Add(observed);
        }
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = (AssetSource?)observed ?? fileSource,
            FileName = fileName,
            OutputStem = Path.GetFileNameWithoutExtension(fileName),
            SourceKind = ModelSourceKind.Psx,
            PsxEngineProfile = PsxEngineProfileResolver.Resolve(fileSource, token),
            PsxStillPose = tile && super,
            IncludeLevelObjects = !tile,
            CancellationToken = token
        });
    }

    private static PsxFace Triangle(uint a, uint b, uint c) => new()
    {
        Flags = PsxFaceFlags.TriangleBit,
        Index0 = a,
        Index1 = b,
        Index2 = c
    };

    /// <summary>A mesh whose one stitch reference, vertex 3, names no source, as the reader counts it.</summary>
    private static PsxMesh StitchedMesh(List<PsxVertex> vertices, params PsxFace[] faces) => new()
    {
        Vertices = vertices,
        Normals = [],
        Faces = [.. faces],
        StitchFailureCount = 1
    };

    /// <summary>A mesh with the raw face records the reader keeps, one per flag word.</summary>
    private static PsxMesh RecordedMesh(List<PsxVertex> vertices, PsxFace[] faces, PsxFace[] invisibleFaces,
        params ushort[] recordFlags) => new()
    {
        Vertices = vertices,
        Normals = [],
        Faces = [.. faces],
        InvisibleFaces = invisibleFaces,
        FaceReadInfos = recordFlags.Select(static (flags, index) => new PsxFaceReadInfo
        {
            RawFaceIndex = index,
            Offset = 0,
            Flags = flags,
            Length = 0,
            BytesConsumed = 0,
            UnderreadBytes = 0,
            OverreadBytes = 0,
            IsLengthAligned = true
        }).ToList()
    };

    private static PsxMeshFile FileOf(List<PsxMesh> meshes, Dictionary<uint, PsxAttachmentVertex>? attachments) => new()
    {
        Version = 3,
        Objects = meshes.Select(static (_, index) => new PsxMeshObject { MeshIndex = (ushort)index }).ToList(),
        Meshes = meshes,
        MeshNameHashes = new uint[meshes.Count],
        TextureHashes = [],
        AttachmentVertexMap = attachments ?? new Dictionary<uint, PsxAttachmentVertex>()
    };
}
