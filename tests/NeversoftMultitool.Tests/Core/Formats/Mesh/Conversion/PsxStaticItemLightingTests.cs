// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks that a static item's lit faces carry the engine light in their packet colour — each corner's authored
///     colour times the default rig's light for the normal it uses — and that a mesh reached only through another
///     mesh's NextLOD is never drawn. Expected bytes are hand-computed from the rig's fixed-point table. A console
///     port's lit item takes the rig only when the port's executable carries it.
/// </summary>
public sealed class PsxStaticItemLightingTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Identity = "archive:7::occurrence:12::lit.PSX";
    private const uint TextureHash = 0x12345678;
    private const ushort Lit = 0x0004;
    private const ushort CornerNormals = 0x0008;

    /// <summary>What Spider-Man's executable proves: a wibble gate of 6 and the default item rig.</summary>
    private static readonly PsxEngineProfile WithDefaultRig = new(6, true);

    // PS1 space is Y-down: -Y faces up.
    private static readonly PsxNormal Up = new() { Y = -1 };
    private static readonly PsxNormal Down = new() { Y = 1 };
    private static readonly PsxNormal Forward = new() { Z = 1 };
    private static readonly PsxNormal Back = new() { Z = -1 };

    /// <summary>
    ///     A flat lit face uses its face normal: +Z stores (2528, 2528, 2528), reloaded as (2528, 2529, 2529), so
    ///     (200, 128, 64) becomes (123, 79, 39) on every corner, and the packet stays flat.
    /// </summary>
    [Fact]
    public void FlatLitFaceCarriesItsColourTimesTheDefaultRig()
    {
        var document = Write(Face(Lit, normalIndex: 0), [Forward]);

        Assert.All(Corners(document), static vertex =>
        {
            Assert.Equal((123, 79, 39), PacketBytes(vertex));
            Assert.Equal(new Vector3(1f, 0f, 1f), vertex.PsxPrimitiveFlags);
        });
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, Identity, out _, out var reason,
            TestContext.Current.CancellationToken), reason);
    }

    /// <summary>
    ///     Face flag 0x0008 lights each corner from its own vertex normal, so the face is drawn Gouraud-shaded:
    ///     up (135, 119, 71), down (223, 79, 15), forward (123, 79, 39) and back, ambient only, (23, 15, 7).
    /// </summary>
    [Fact]
    public void CornerNormalsLightEachCornerAndDrawTheFaceGouraudShaded()
    {
        var document = Write(Face(Lit | CornerNormals, normalIndex: 4), [Up, Down, Forward, Back, Forward]);
        (int, int, int)[] expected = [(135, 119, 71), (223, 79, 15), (123, 79, 39), (23, 15, 7)];

        var corners = Corners(document);
        Assert.Equal(6, corners.Length);
        Assert.All(corners, vertex =>
        {
            Assert.Equal(expected[Slot(vertex.Position)], PacketBytes(vertex));
            Assert.Equal(new Vector3(1f, 1f, 1f), vertex.PsxPrimitiveFlags);
        });
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, Identity, out _, out var reason,
            TestContext.Current.CancellationToken), reason);
    }

    /// <summary>
    ///     The light is fixed in the world: turning the item half a turn about X points its +Z normal at -Z, which
    ///     no light reaches, leaving the ambient (480 per channel): (23, 15, 7).
    /// </summary>
    [Fact]
    public void LightStaysFixedInTheWorldWhenThePlacementTurnsTheItem()
    {
        var turned = new Dictionary<int, IReadOnlyList<PsxLevelObjectPlacement>>
        {
            [0] = [new PsxLevelObjectPlacement(0, Matrix4x4.CreateRotationX(MathF.PI))]
        };
        var document = Write(Face(Lit, normalIndex: 0), [Forward], placements: turned);

        Assert.All(Corners(document), static vertex => Assert.Equal((23, 15, 7), PacketBytes(vertex)));
    }

    /// <summary>A named rig replaces the default: the skater rig stores 2272 for +Z, giving (110, 71, 35).</summary>
    [Fact]
    public void ANamedRigReplacesTheDefault()
    {
        var document = Write(Face(Lit, normalIndex: 0), [Forward], engineLight: PsxEngineLight.Skater);

        Assert.All(Corners(document), static vertex => Assert.Equal((110, 71, 35), PacketBytes(vertex)));
    }

    /// <summary>A face without the lit flag keeps its authored colour beside the light.</summary>
    [Fact]
    public void AnUnlitFaceKeepsItsAuthoredColour()
    {
        var document = Write(Face(0, normalIndex: 0), [Forward]);

        Assert.All(Corners(document), static vertex => Assert.Equal((200, 128, 64), PacketBytes(vertex)));
    }

    /// <summary>
    ///     Apocalypse's executable has no default rig, and a file with no executable found proves none, so lit faces
    ///     keep their authored colour and the packet route keeps refusing them.
    /// </summary>
    /// <param name="apocalypse">Whether the profile is Apocalypse's (no gate, no rig) rather than unknown.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AGameWithoutAKnownRigKeepsTheAuthoredColourAndItsCompatibilityPresentation(bool apocalypse)
    {
        var document = apocalypse
            ? Write(Face(Lit, normalIndex: 0), [Forward], PsxMeshFormatRevision.ApocalypseV3, new PsxEngineProfile(null, false))
            : Write(Face(Lit, normalIndex: 0), [Forward], profile: PsxEngineProfile.Unknown);

        Assert.All(Corners(document), static vertex => Assert.Equal((200, 128, 64), PacketBytes(vertex)));
        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, Identity, out var scene,
            out var reason, TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.Contains("lighting", reason, StringComparison.Ordinal);
    }

    /// <summary>
    ///     A console port's own executable decides, through the resolver from its folder, whether a lit item face takes
    ///     the default rig. THPS2 for Dreamcast and THPS2X for Xbox carry it, so the face is lit with the PS1 steps
    ///     (the ports' renderers were not read) and the packet preview admits it. The Spider-Man Dreamcast
    ///     prototype's 1ST_READ.BIN does not carry it and SpideyPC.exe is not read, so the face keeps its authored
    ///     colour and the packet preview refuses it. The item is the synthetic quad: no v3 or v4 file of either lit
    ///     port has a lit static item, since every lit v4 file there is a character with HIER and an animation chunk.
    /// </summary>
    /// <param name="build">The port's build folder.</param>
    /// <param name="executable">The port's main executable.</param>
    /// <param name="light">Whether the resolver finds the default item light for that folder.</param>
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-10-11, DC - Final)", "1ST_READ.BIN", true)]
    [InlineData("Tony Hawk's Pro Skater 2X (2001-11-3, Xbox - Final)", "default.xbe", true)]
    [InlineData("Spider-Man (2001-1-16, DC - Prototype)", "1ST_READ.BIN", false)]
    [InlineData("Spider-Man (2001-8-20, PC - Final)", "SpideyPC.exe", false)]
    public void APortsExecutableDecidesWhetherALitItemIsLitAndAdmitted(string build, string executable, bool light)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} {executable} is not available.");
        var token = TestContext.Current.CancellationToken;
        var profile = PsxEngineProfileResolver.ResolveFromFolder(Path.GetDirectoryName(path)!, token);
        Assert.Equal(new PsxEngineProfile(null, light), profile);

        var document = Write(Face(Lit, normalIndex: 0), [Forward], profile: profile);
        var admitted = PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(document, Identity, out var scene,
            out var reason, token);

        var expected = light ? (123, 79, 39) : (200, 128, 64);
        Assert.All(Corners(document), vertex => Assert.Equal(expected, PacketBytes(vertex)));
        if (light)
        {
            Assert.True(admitted, reason);
            Assert.NotNull(scene);
            return;
        }

        Assert.False(admitted);
        Assert.Null(scene);
        Assert.Contains("no engine light rig", reason, StringComparison.Ordinal);
    }

    /// <summary>
    ///     l7a3_g has 24 meshes whose NextLOD points at meshes 223-230, which no item names. The file is admitted and
    ///     every drawn node belongs to an item drawing its own mesh, never one of those eight.
    /// </summary>
    [Fact]
    public void LevelWithLowerDetailMeshesIsAdmittedAndDrawsOnlyItsItemsOwnMeshes()
    {
        var found = paths.FindSampleFile(SpiderMan, "l7a3_g.psx");
        Assert.SkipWhen(found is null, "The original Spider-Man PlayStation disc files are unavailable.");
        var path = found!;
        var token = TestContext.Current.CancellationToken;
        var document = Parse(path, "l7a3_g", token);
        var file = Assert.IsType<PsxNativeSource>(document.NativeSource).File;

        Assert.Equal(24, file.Meshes.Count(static mesh => mesh.LodNextMeshIndex != ushort.MaxValue));
        var lowerDetailOnly = PsxGeometryHelpers.BuildPsxLodVariantSet(file);
        lowerDetailOnly.ExceptWith(file.Objects.Select(static item => (int)item.MeshIndex));
        Assert.Equal(Enumerable.Range(223, 8), lowerDetailOnly.Order());

        var drawn = document.Nodes
            .Select(static node => ObjectIndexOf(node.Name))
            .Where(static index => index >= 0)
            .Distinct()
            .ToArray();
        Assert.NotEmpty(drawn);
        Assert.All(drawn, index => Assert.False(lowerDetailOnly.Contains(file.Objects[index].MeshIndex)));

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, path, out SharedModelDocument? scene,
            out var reason, token, stillFrame: true), reason);
        Assert.NotNull(scene);
    }

    /// <summary>
    ///     l8a5_o mesh 1 has 22 vertices, 46 normals and 23 lit textured faces coloured 255,255,255 that light each
    ///     corner from its own normal. The file is admitted, and the coloured default rig reaches its packets.
    /// </summary>
    [Fact]
    public void ObjectBankWithLitFacesIsAdmittedWithTheLightInItsPackets()
    {
        var found = paths.FindSampleFile(SpiderMan, "l8a5_o.psx");
        Assert.SkipWhen(found is null, "The original Spider-Man PlayStation disc files are unavailable.");
        var path = found!;
        var token = TestContext.Current.CancellationToken;
        var document = Parse(path, "l8a5_o", token);
        var file = Assert.IsType<PsxNativeSource>(document.NativeSource).File;
        var mesh = file.Meshes[1];

        Assert.Equal(22, mesh.Vertices.Count);
        Assert.Equal(46, mesh.Normals.Count);
        var litFaces = mesh.Faces.Where(PsxEngineLightBake.IsLit).ToArray();
        Assert.Equal(23, litFaces.Length);
        Assert.All(litFaces, static face =>
        {
            Assert.True(PsxEngineLightBake.UsesCornerNormals(face));
            Assert.True(face.IsTextured);
            Assert.Equal((255, 255, 255), ((int)face.R, (int)face.G, (int)face.B));
        });

        var corners = document.Nodes
            .Where(static node => ObjectIndexOf(node.Name) == 1 && node.MeshIndex is not null)
            .SelectMany(node => document.Meshes[node.MeshIndex!.Value].Primitives)
            .SelectMany(static primitive => primitive.Vertices)
            .ToArray();
        Assert.NotEmpty(corners);
        // Unlit, a 255 textured face's packet is white; the default rig is warm below and cool above.
        Assert.Contains(corners, static vertex =>
            vertex.PsxPrimitiveFlags.Y == 1f && PacketBytes(vertex) is var (r, _, b) && r != b);

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV4ForNativePreview(document, path, out SharedModelDocument? scene,
            out var reason, token, stillFrame: true), reason);
        Assert.NotNull(scene);
    }

    private static ModelDocument Parse(string path, string stem, CancellationToken token)
    {
        var source = new FileSystemAssetSource(path);
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source, FileName = source.EntryName, OutputStem = stem, SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = false, CancellationToken = token
        });
    }

    /// <summary>Authors one textured flat quad coloured (200, 128, 64).</summary>
    private static PsxFace Face(ushort lighting, uint normalIndex)
    {
        return new PsxFace
        {
            Flags = (ushort)(PsxFaceFlags.TexturePayload | lighting),
            IsQuad = true, IsTextured = true, TextureHash = TextureHash, NormalIndex = normalIndex,
            Index0 = 0, Index1 = 1, Index2 = 2, Index3 = 3, R = 200, G = 128, B = 64, Mode = 0x2C
        };
    }

    /// <summary>
    ///     Runs the production static writer over one quad, with the engine profile on both the writer context and
    ///     the native source, as an import sets them. Without a profile the quad is written as Spider-Man's.
    /// </summary>
    private static ModelDocument Write(
        PsxFace face,
        List<PsxNormal> normals,
        PsxMeshFormatRevision revision = PsxMeshFormatRevision.Unknown,
        PsxEngineProfile? profile = null,
        PsxEngineLight? engineLight = null,
        IReadOnlyDictionary<int, IReadOnlyList<PsxLevelObjectPlacement>>? placements = null)
    {
        var engineProfile = profile ?? WithDefaultRig;
        var file = new PsxMeshFile
        {
            Version = 3,
            FormatRevision = revision,
            ScaleDivisor = 1,
            TranslationDivisor = 1,
            Objects = [new PsxMeshObject { MeshIndex = 0, ParentIndex = -1 }],
            MeshNameHashes = [1],
            TextureHashes = [TextureHash],
            Meshes = [new PsxMesh
            {
                Flags = 8u, VertexCount = 4, LodNextMeshIndex = ushort.MaxValue,
                Vertices = [new PsxVertex(), new PsxVertex { X = 1 }, new PsxVertex { Y = 1 }, new PsxVertex { X = 1, Y = 1 }],
                Normals = normals,
                Faces = [face]
            }]
        };
        var document = new ModelDocument
        {
            Name = "lit",
            SourceKind = ModelSourceKind.Psx,
            PreserveVertexNormals = true,
            NativeSource = new PsxNativeSource(file, _ => OpaquePng(), null) { EngineProfile = engineProfile }
        };
        var context = new PsxGeometryWriter.PsxGeometryWriterContext
        {
            EngineLight = engineLight,
            EngineProfile = engineProfile
        };
        PsxGeometryWriter.PopulatePsx(document, file, _ => OpaquePng(), context: context, objectPlacements: placements);
        return document;
    }

    private static ModelVertex[] Corners(ModelDocument document)
    {
        return document.Meshes
            .SelectMany(static mesh => mesh.Primitives)
            .SelectMany(static primitive => primitive.Vertices)
            .ToArray();
    }

    /// <summary>The source corner of an emitted vertex: glTF Y is the source Y negated.</summary>
    private static int Slot(Vector3 position)
    {
        return (int)MathF.Round(position.X) + 2 * (int)MathF.Round(-position.Y);
    }

    /// <summary>The packet colour as the bytes the GPU receives.</summary>
    private static (int R, int G, int B) PacketBytes(ModelVertex vertex)
    {
        var packet = vertex.PsxPacketColor ?? throw new InvalidDataException("A PS1 corner lost its packet colour.");
        return ((int)MathF.Round(packet.X * 255f), (int)MathF.Round(packet.Y * 255f), (int)MathF.Round(packet.Z * 255f));
    }

    /// <summary>The item index in a static writer node name such as object_012 or object_012__blend003.</summary>
    private static int ObjectIndexOf(string nodeName)
    {
        const string prefix = "object_";
        var at = nodeName.IndexOf(prefix, StringComparison.Ordinal);
        if (at < 0 || at + prefix.Length + 3 > nodeName.Length)
        {
            return -1;
        }

        return int.TryParse(nodeName.AsSpan(at + prefix.Length, 3), out var index) ? index : -1;
    }

    /// <summary>Returns an independently encoded four-pixel opaque RGBA8 PNG.</summary>
    private static byte[] OpaquePng() => Convert.FromHexString(
        "89504E470D0A1A0A0000000D4948445200000004000000010806000000F93C0FCD0000001A49444154789C63F828C8FC9FF5BDFC7F6EFDC7FFEF1FE5FD0F0044BD08E35AAC20E50000000049454E44AE426082");
}
