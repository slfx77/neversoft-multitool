// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Media.Images;
using ModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The PS1 packet route's interactive view draws a v3 file's colour pulses and texture wibbles as its build's render
///     setup leaves them every second vertical blank, keeps them stored for a still, and refuses a file whose build or
///     region was not read.
/// </summary>
public sealed class PsxPacketSurfaceSceneTests
{
    private const string Identity = "archive:7::occurrence:12::level_o.psx";
    private const uint TextureHash = 0x12345678;
    private const ushort TextureWindow = 0x0020;
    private const ushort Lit = 0x0004;

    /// <summary>A pulse on colour-table entry 0: two eight-vblank keys.</summary>
    private static readonly PsxColourPulseKey[] PulseKeys = [new(200, 40, 40, 8), new(40, 200, 40, 8)];

    /// <summary>The record corners: base texels and U amplitude 6 at four phases; V has no sine.</summary>
    private static readonly PsxTextureWibbleVertex[] Record =
        [new(0, 0, 0x60, 0), new(7, 0, 0x64, 0), new(0, 7, 0x68, 0), new(7, 7, 0x6C, 0)];

    /// <summary>THPS2 2000-3-29's facts: gate 6, the capped tile wrap, one Xblank per NTSC vertical blank, the lit helper.</summary>
    private static readonly PsxEngineProfile GateSix = new(6, true, null,
        new PsxSurfaceEffectProfile(true, false, 256, false, false, true, true, true));

    /// <summary>THPS2 final's facts: gate 2 and the return on region 255.</summary>
    private static readonly PsxEngineProfile GateTwoRegion255 = new(2, true, null,
        new PsxSurfaceEffectProfile(true, true, 256, false, false, true, true, true));

    /// <summary>
    ///     Gate-6 facts shaped like SLUS_008.75's: every call read, ring named for the wibble routine, and the items
    ///     region passed to the pulse routine only.
    /// </summary>
    private static readonly PsxEngineProfile NamedRegionBuild = GateSix with
    {
        SurfaceEffects = GateSix.SurfaceEffects! with
        {
            WibblesItems = false,
            EveryCallRead = true,
            NamedRegions = PsxSurfaceEffectNamedRegions.Create([new("ring", PsxSurfaceEffectKinds.Wibbles)])
        }
    };

    /// <summary>
    ///     An object file of a gate-6 build is admitted with its surface clock, and each corner of the per-frame stream
    ///     is the pulse clock's packet colour and the wibble clock's texel centre as the last render setup before
    ///     vertical blanks 0, 1, 3, 60 and 1000 left them.
    /// </summary>
    [Fact]
    public void AnObjectFileOfAKnownBuildAnimatesAsTheRoutinesRunIt()
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture("level_o", GateSix, lit: false);

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            token), reason);
        Assert.True(PsxNativeColourPulse.HasPresentationClock(scene));
        var frame = PsxPacketSurfaceFrame.TryCreate(scene, token);
        Assert.NotNull(frame);
        Assert.True(frame.Draws(0, 0));
        var vertices = source.Meshes[0].Primitives[0].Vertices;
        var clock = GateSix.SurfaceEffects!.Clock;
        foreach (var vblanks in new long[] { 0, 1, 3, 60, 1000 })
        {
            frame.Evaluate(vblanks);
            var face = vertices[0].TextureWibble!.Value.ToFace();
            var u = new int[4];
            var v = new int[4];
            Assert.True(PsxTextureWibbleClock.Evaluate(face, clock.XblanksNowAt(vblanks), true, u, v));
            var entry = PsxPacketPulseClock.Evaluate(PulseKeys, 0, 0, clock.PulseTimeAt(vblanks));
            for (var index = 0; index < vertices.Length; index++)
            {
                var (colour, coordinate) = Corner(frame, index);
                var slot = vertices[index].TextureWibble!.Value.FaceSlot;
                Assert.Equal(PsxPacketSurfaceFrame.TexelCoordinate(u[slot], v[slot], 8, 8), coordinate);
                Assert.Equal(slot == 0 ? PsxPacketPulseClock.Unlit(entry) : vertices[index].PsxPacketColor!.Value, colour);
            }
        }
    }

    /// <summary>One picture keeps every surface as stored and carries no clock or table.</summary>
    [Fact]
    public void AStillKeepsEverySurfaceAsStored()
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture("level_o", GateSix, lit: false);

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            token, stillFrame: true), reason);
        Assert.Empty(scene.Animations);
        Assert.Null(PsxPacketSurfaceEffects.ReadScene(scene, token));
        Assert.All(scene.Meshes.SelectMany(static mesh => mesh.Primitives),
            static primitive => Assert.False(PsxPacketSurfaceEffects.IsDeclared(primitive)));
    }

    /// <summary>
    ///     An engine-lit corner whose entry pulses takes the pulse through the light stored for its normal, which the
    ///     GLB and .blend channel tables cannot carry, so its channel code stays 0.
    /// </summary>
    [Fact]
    public void ALitCornerPulsesThroughItsStoredLight()
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture("level_o", GateSix, lit: true);
        var vertices = source.Meshes[0].Primitives[0].Vertices;
        var corner = Assert.Single(vertices, static vertex => vertex.PsxLitPulse is not null && vertex.TextureWibble!.Value.FaceSlot == 0);
        Assert.Equal(0, corner.ColourPulseChannel);

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            token), reason);
        var frame = PsxPacketSurfaceFrame.TryCreate(scene, token)!;
        var index = Array.IndexOf(vertices, corner);
        var light = corner.PsxLitPulse!.Value.Light;
        var clock = GateSix.SurfaceEffects!.Clock;
        foreach (var vblanks in new long[] { 0, 1, 3, 60, 1000 })
        {
            frame.Evaluate(vblanks);
            var entry = PsxPacketPulseClock.Evaluate(PulseKeys, 0, 0, clock.PulseTimeAt(vblanks));
            Assert.Equal(PsxPacketPulseClock.Lit(entry, light), Corner(frame, index).Colour);
        }
    }

    /// <summary>
    ///     A file is refused, for the reason, when its build or the region the game loads it into was not read, when
    ///     the game reaches it only by a lookup by name or in a two-player game, or when its lit corners pulse in a
    ///     build whose lit helper was not read.
    /// </summary>
    /// <param name="name">The file's stem.</param>
    /// <param name="build">Which facts the build's executable gave.</param>
    /// <param name="lit">Whether the pulsed corner is engine-lit.</param>
    [Theory]
    [InlineData("level_o", "unknown", false)]
    [InlineData("prop", "gate-six", false)]
    [InlineData("c_taxi", "gate-two-region-255", false)]
    [InlineData("level_o2", "gate-two-region-255", false)]
    [InlineData("items", "no-items-calls", false)]
    [InlineData("level_o", "no-lit-helper", true)]
    public void AFileWhoseSurfacesAreNotUnderstoodIsRefused(string name, string build, bool lit)
    {
        var profile = build switch
        {
            "unknown" => new PsxEngineProfile(6, true),
            "gate-six" => GateSix,
            "gate-two-region-255" => GateTwoRegion255,
            "no-items-calls" => GateSix with
            {
                SurfaceEffects = GateSix.SurfaceEffects! with { PulsesItems = false, WibblesItems = false }
            },
            "no-lit-helper" => GateSix with
            {
                SurfaceEffects = GateSix.SurfaceEffects! with { LightsColourTableEntries = false }
            },
            _ => throw new ArgumentOutOfRangeException(nameof(build))
        };
        var source = Fixture(name, profile, lit);

        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            TestContext.Current.CancellationToken));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out _, out reason,
            TestContext.Current.CancellationToken, stillFrame: true), reason);
    }

    /// <summary>
    ///     Environment geometry, the object file the level script names and THPS4's items file animate in the
    ///     region-255 builds too.
    /// </summary>
    /// <param name="name">The file's stem.</param>
    [Theory]
    [InlineData("level_g")]
    [InlineData("level_o")]
    [InlineData("sk4items")]
    public void KnownRegionsAnimateInTheRegion255Builds(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture(name, GateTwoRegion255, lit: false);

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            token), reason);
        Assert.NotNull(PsxPacketSurfaceEffects.ReadScene(scene, token));
    }

    /// <summary>
    ///     Where every call was read, a file whose wibbles never run is drawn still at its stored coordinates: one that
    ///     nothing else animates carries no table or stream, and the items file keeps its pulse with no wibble record
    ///     on any corner.
    /// </summary>
    /// <param name="name">The file's stem.</param>
    /// <param name="pulsed">Whether the fixture's corner 0 is on a pulsed entry.</param>
    [Theory]
    [InlineData("prop", false)]
    [InlineData("items", true)]
    public void WibblesThatNeverRunAreDrawnStill(string name, bool pulsed)
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture(name, NamedRegionBuild, lit: false, pulsed, storedAtBase: true);

        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            token), reason);
        var corners = scene.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Where(static primitive => PsxPacketSurfaceEffects.IsDeclared(primitive))
            .SelectMany(static primitive => Enumerable.Range(0, primitive.Attributes[^1].Count)
                .Select(index => PsxPacketSurfaceCorner.Read(primitive.Attributes[^1].GetTupleBytes(index))))
            .ToArray();
        Assert.All(corners, static corner => Assert.Null(corner.Wibble));
        Assert.Equal(pulsed, corners.Any(static corner => corner.Channel != 0));
        Assert.Equal(pulsed, PsxPacketSurfaceEffects.ReadScene(scene, token) is not null);
    }

    /// <summary>
    ///     A never-run wibble whose face stored other coordinates than its record's base, and a never-run pulse, are
    ///     refused for an interactive view, since the parse does not keep what the game shows; a still is admitted.
    /// </summary>
    /// <param name="name">The file's stem.</param>
    /// <param name="pulsed">Whether the fixture's corner 0 is on a pulsed entry.</param>
    /// <param name="storedAtBase">Whether the face stored its record's base texels as its own coordinates.</param>
    [Theory]
    [InlineData("prop", false, false)]
    [InlineData("ring", true, true)]
    public void EffectsThatNeverRunAndAreNotKeptAreRefused(string name, bool pulsed, bool storedAtBase)
    {
        var token = TestContext.Current.CancellationToken;
        var source = Fixture(name, NamedRegionBuild, lit: false, pulsed, storedAtBase);

        Assert.False(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out var scene, out var reason,
            token));
        Assert.Null(scene);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.True(PsxV6StaticSceneAdapter.TryAdaptV3ForNativePreview(source, Identity, out _, out reason, token,
            stillFrame: true), reason);
    }

    private static (Vector4 Colour, Vector2 Coordinate) Corner(PsxPacketSurfaceFrame frame, int vertex)
    {
        var at = frame.Range(0, 0).Offset + vertex * PsxPacketSurfaceFrame.Stride;
        var floats = new float[6];
        for (var word = 0; word < floats.Length; word++)
        {
            floats[word] = BinaryPrimitives.ReadSingleLittleEndian(frame.Bytes.AsSpan(at + word * 4));
        }

        return (new Vector4(floats[0], floats[1], floats[2], floats[3]), new Vector2(floats[4], floats[5]));
    }

    /// <summary>
    ///     One textured Gouraud quad in a texture window over an 8 by 8 texture, its corner 0 on the pulsed colour-table
    ///     entry and every corner wibbled by one record, written by the production writer.
    /// </summary>
    /// <param name="name">The file's stem.</param>
    /// <param name="profile">The build's engine profile.</param>
    /// <param name="lit">Whether the face is engine-lit.</param>
    /// <param name="pulsed">Whether entry 0 pulses; without the pulse it is a plain colour.</param>
    /// <param name="storedAtBase">
    ///     Whether the face stored the record's base texels as its own coordinates; otherwise it stored (0,0) at every
    ///     corner.
    /// </param>
    private static ModelDocument Fixture(string name, PsxEngineProfile profile, bool lit, bool pulsed = true,
        bool storedAtBase = false)
    {
        var rgba = new byte[8 * 8 * 4];
        for (var texel = 0; texel < 8 * 8; texel++)
        {
            rgba[texel * 4] = 200;
            rgba[texel * 4 + 1] = 120;
            rgba[texel * 4 + 2] = 60;
            rgba[texel * 4 + 3] = 255;
        }

        var png = PngExporter.WritePngToMemory(8, 8, rgba);
        var frameZero = PsxColourPulseEvaluator.Evaluate(PulseKeys, 0, 0);
        var face = new PsxFace
        {
            Flags = (ushort)(PsxFaceFlags.TexturePayload | PsxFaceFlags.Gouraud | TextureWindow | (lit ? Lit : 0)),
            IsQuad = true, IsTextured = true, IsGouraud = true, TextureHash = TextureHash,
            Index0 = 0, Index1 = 1, Index2 = 2, Index3 = 3, R = 0, G = 1, B = 2, Mode = 3,
            TextureCoordinates = storedAtBase
                ? [.. Record.Select(static corner => new PsxTextureCoordinate(corner.U, corner.V))]
                : [default, default, default, default]
        };
        face.ApplyTextureWibble(new PsxTextureWibble
        {
            UVelocity = 64, VVelocity = 0, Frequency = 512, StoredZeroUAmplitudes = false, StoredZeroVAmplitudes = false,
            LargestUAmplitude = 6, LargestVAmplitude = 0, Vertices = Record
        });
        var file = new PsxMeshFile
        {
            Version = 3,
            ScaleDivisor = 1,
            TranslationDivisor = 1,
            Objects = [new PsxMeshObject { MeshIndex = 0, ParentIndex = -1 }],
            MeshNameHashes = [1],
            TextureHashes = [TextureHash],
            GouraudPalette =
            [
                new Vector4(frameZero.X / 255f, frameZero.Y / 255f, frameZero.Z / 255f, 1),
                new Vector4(.5f, .5f, .5f, 1), new Vector4(.25f, .5f, .75f, 1), new Vector4(.75f, .25f, .5f, 1)
            ],
            ColourPulses = pulsed
                ? [new PsxColourPulse { ColourIndex = 0, InitialKeyIndex = 0, InitialTimeAccumulator = 0, Keys = PulseKeys }]
                : [],
            Meshes =
            [
                new PsxMesh
                {
                    Flags = 8u, VertexCount = 4, LodNextMeshIndex = ushort.MaxValue,
                    Vertices = [new PsxVertex(), new PsxVertex { X = 1 }, new PsxVertex { Y = 1 }, new PsxVertex { X = 1, Y = 1 }],
                    Normals = [new PsxNormal { Z = 1 }],
                    Faces = [face]
                }
            ]
        };
        var source = new ModelDocument
        {
            Name = name,
            SourceKind = ModelSourceKind.Psx,
            PreserveVertexNormals = true,
            NativeSource = new PsxNativeSource(file, _ => png, null) { EngineProfile = profile }
        };
        PsxGeometryWriter.PopulatePsx(source, file, _ => png,
            context: new PsxGeometryWriter.PsxGeometryWriterContext { EngineProfile = profile });
        return source;
    }
}
