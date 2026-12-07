// SPDX-License-Identifier: 0BSD

using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks the PS1 collision classes, their colours and the dialect each overlay group is read under.</summary>
public sealed class PsxCollisionClassifierTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string Thps2 = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>THPS classes follow GetFaceFlags; the first matching test wins.</summary>
    [Theory]
    [InlineData(0x0001, PsxCollisionClass.NoCollide)]
    [InlineData(0x0101, PsxCollisionClass.NoCollide)]
    [InlineData(0x0002, PsxCollisionClass.Trigger)]
    // Function class three is a trigger, not the rejected class one.
    [InlineData(0x0003, PsxCollisionClass.Trigger)]
    [InlineData(0x0142, PsxCollisionClass.Trigger)]
    [InlineData(0x0040, PsxCollisionClass.AirGuide)]
    [InlineData(0x01C0, PsxCollisionClass.AirGuide)]
    [InlineData(0x0180, PsxCollisionClass.WallNoRide)]
    [InlineData(0x0100, PsxCollisionClass.WallRide)]
    // A wall is never skateable, so its tagged-poly bit does not launch.
    [InlineData(0x0120, PsxCollisionClass.WallRide)]
    [InlineData(0x0020, PsxCollisionClass.VertLaunch)]
    [InlineData(0x00A0, PsxCollisionClass.VertLaunch)]
    [InlineData(0x0080, PsxCollisionClass.Ground)]
    [InlineData(0x0000, PsxCollisionClass.Ground)]
    // Terrain and camera bits do not change the class.
    [InlineData(0x1E10, PsxCollisionClass.Ground)]
    public void ThpsDialect_FirstMatchingTestWins(ushort flags, PsxCollisionClass expected)
    {
        Assert.Equal(expected, PsxCollisionClassifier.Classify(flags, PsxCollisionDialect.Thps));
    }

    /// <summary>Spider-Man's reused bits never become skate classes under the generic reading.</summary>
    [Theory]
    [InlineData(0x0001, PsxCollisionClass.NoCollide)]
    [InlineData(0x0002, PsxCollisionClass.Trigger)]
    [InlineData(0x0012, PsxCollisionClass.Trigger)]
    [InlineData(0x0010, PsxCollisionClass.SolidCameraBlocking)]
    [InlineData(0x0014, PsxCollisionClass.SolidCameraBlocking)]
    // Spider-Man's 0x0110 is not a THPS wall.
    [InlineData(0x0110, PsxCollisionClass.SolidCameraBlocking)]
    [InlineData(0x0000, PsxCollisionClass.Solid)]
    [InlineData(0x0004, PsxCollisionClass.Solid)]
    [InlineData(0x0180, PsxCollisionClass.Solid)]
    // Spider-Man's undrawn 0x0044 faces are not THPS air guides.
    [InlineData(0x0044, PsxCollisionClass.Solid)]
    [InlineData(0x0800, PsxCollisionClass.Solid)]
    public void GenericDialect_ReadsOnlyTheSharedBits(ushort flags, PsxCollisionClass expected)
    {
        Assert.Equal(expected, PsxCollisionClassifier.Classify(flags, PsxCollisionDialect.Generic));
    }

    /// <summary>Every 16-bit value stays inside its own dialect's class set.</summary>
    [Fact]
    public void EachDialectProducesOnlyItsOwnClasses()
    {
        PsxCollisionClass[] shared = [PsxCollisionClass.NoCollide, PsxCollisionClass.Trigger];
        PsxCollisionClass[] generic = [.. shared, PsxCollisionClass.SolidCameraBlocking, PsxCollisionClass.Solid];
        PsxCollisionClass[] thps =
        [
            .. shared, PsxCollisionClass.AirGuide, PsxCollisionClass.WallNoRide, PsxCollisionClass.WallRide,
            PsxCollisionClass.VertLaunch, PsxCollisionClass.Ground
        ];

        for (var value = 0; value <= ushort.MaxValue; value++)
        {
            var flags = (ushort)value;
            Assert.Contains(PsxCollisionClassifier.Classify(flags, PsxCollisionDialect.Generic), generic);
            Assert.Contains(PsxCollisionClassifier.Classify(flags, PsxCollisionDialect.Thps), thps);
        }
    }

    /// <summary>Ordinary ground and solid faces keep the overlay's green; classes drawn together never share a colour.</summary>
    [Fact]
    public void OrdinaryFacesStayGreenAndShownClassesAreDistinct()
    {
        Assert.Equal(0x00FF00u, PsxCollisionClassifier.Colour(PsxCollisionClass.Ground));
        Assert.Equal(0x00FF00u, PsxCollisionClassifier.Colour(PsxCollisionClass.Solid));
        Assert.Equal("#00FF00", PsxCollisionClassifier.ColourHex(PsxCollisionClass.Ground));

        PsxCollisionClass[] thps =
        [
            PsxCollisionClass.NoCollide, PsxCollisionClass.Trigger, PsxCollisionClass.AirGuide,
            PsxCollisionClass.WallNoRide, PsxCollisionClass.WallRide, PsxCollisionClass.VertLaunch,
            PsxCollisionClass.Ground
        ];
        PsxCollisionClass[] generic =
        [
            PsxCollisionClass.NoCollide, PsxCollisionClass.Trigger, PsxCollisionClass.SolidCameraBlocking,
            PsxCollisionClass.Solid
        ];
        Assert.Distinct(thps.Select(PsxCollisionClassifier.Colour));
        Assert.Distinct(generic.Select(PsxCollisionClassifier.Colour));
        Assert.Distinct(Enum.GetValues<PsxCollisionClass>().Select(PsxCollisionClassifier.Name));
        Assert.Equal("thps", PsxCollisionClassifier.Name(PsxCollisionDialect.Thps));
        Assert.Equal("generic", PsxCollisionClassifier.Name(PsxCollisionDialect.Generic));
    }

    /// <summary>Only a source bound to a THPS PS1 park is read with the skate meanings.</summary>
    [Theory]
    [InlineData(true, PsxCollisionDialect.Thps)]
    [InlineData(false, PsxCollisionDialect.Generic)]
    public void PopulateOverlay_RecordsTheDialectOfTheSource(bool parkBound, PsxCollisionDialect expected)
    {
        var level = CreateLevel();
        var document = CreateDocument(level, parkBound);

        Assert.Equal(3, PsxInlineCollisionGeometryWriter.PopulateOverlay(document, level));

        var metadata = Assert.Single(document.Meshes).Primitives
            .Select(static primitive => Assert.Single(primitive.NativeMetadata.OfType<PsxCollisionFlagsRenderMetadata>()))
            .ToArray();
        Assert.All(metadata, item => Assert.Equal(expected, item.Dialect));
        var wall = Assert.Single(metadata, static item => item.CollisionFlags == 0x0190);
        Assert.Equal(
            parkBound ? PsxCollisionClass.WallNoRide : PsxCollisionClass.SolidCameraBlocking,
            wall.Class);
    }

    /// <summary>Each exported range carries its class, colour and dialect next to the raw flags.</summary>
    [Fact]
    public void GlbCollisionGroups_CarryClassColourAndDialect()
    {
        var level = CreateLevel();
        var document = CreateDocument(level, true);
        Assert.Equal(3, PsxInlineCollisionGeometryWriter.PopulateOverlay(document, level));

        var (glb, triangles) = new GltfModelExporter().BuildGlbBytes(document);
        Assert.Equal(3, triangles);
        Assert.NotNull(glb);
        using var json = ReadGlbJson(glb);
        var mesh = Assert.Single(json.RootElement.GetProperty("meshes").EnumerateArray());
        Assert.Collection(
            mesh.GetProperty("extras").GetProperty("neversoftCollisionGroups").EnumerateArray(),
            group => AssertGroup(group, 0x0190, "wallNoRide", "#FF3333"),
            group => AssertGroup(group, 0x0240, "airGuide", "#00FFFF"));

        static void AssertGroup(JsonElement group, int flags, string name, string colour)
        {
            Assert.Equal(flags, group.GetProperty("collisionFlags").GetInt32());
            Assert.Equal("thps", group.GetProperty("collisionDialect").GetString());
            Assert.Equal(name, group.GetProperty("collisionClass").GetString());
            Assert.Equal(colour, group.GetProperty("collisionColor").GetString());
        }
    }

    /// <summary>A Spider-Man level is read generically: its 0x0100/0x0080 faces never show as THPS walls.</summary>
    [Fact]
    public void SpiderManLevel_UsesOnlyTheGenericClasses()
    {
        var document = ParseWithCollision(SpiderMan, "l1a1_g.psx", null);
        var metadata = CollisionMetadata(document);

        Assert.All(metadata, static item => Assert.Equal(PsxCollisionDialect.Generic, item.Dialect));
        Assert.Equal(
            [PsxCollisionClass.Trigger, PsxCollisionClass.SolidCameraBlocking, PsxCollisionClass.Solid],
            metadata.Select(static item => item.Class).Distinct().Order());
        // The same faces read with skate meanings would claim walls.
        Assert.Contains(metadata, static item =>
            PsxCollisionClassifier.Classify(item.CollisionFlags, PsxCollisionDialect.Thps) == PsxCollisionClass.WallRide);
    }

    /// <summary>A THPS2 park opened through its executable's level table gets the skate classes; the bare file does not.</summary>
    [Fact]
    public void Thps2Park_UsesTheSkateClassesOnlyWhenBoundToItsPark()
    {
        var executable = paths.FindSampleFile(Thps2, ThpsPsxLevelCatalog.Thps2ExecutableName);
        Assert.SkipWhen(executable is null, "The original THPS2 PlayStation executable is unavailable.");
        var parks = ThpsPsxLevelInstall.ReadCatalog(executable!, TestContext.Current.CancellationToken);
        Assert.True(ThpsPsxLevelCatalog.TryMatch(parks, "skhan.psx", out var park));

        var document = ParseWithCollision(Thps2, "skhan.psx", park);
        var metadata = CollisionMetadata(document);
        Assert.All(metadata, static item => Assert.Equal(PsxCollisionDialect.Thps, item.Dialect));
        Assert.Equal(
            [
                PsxCollisionClass.Trigger, PsxCollisionClass.AirGuide, PsxCollisionClass.WallNoRide,
                PsxCollisionClass.WallRide, PsxCollisionClass.VertLaunch, PsxCollisionClass.Ground
            ],
            metadata.Select(static item => item.Class).Distinct().Order());

        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        var unbound = ModelDocument.CreateNative("skhan", ModelSourceKind.Psx,
            new PsxNativeSource(native.File, static _ => null, null));
        Assert.True(PsxInlineCollisionGeometryWriter.PopulateOverlay(unbound, native.File) > 0);
        Assert.All(CollisionMetadata(unbound), static item => Assert.Equal(PsxCollisionDialect.Generic, item.Dialect));
    }

    private ModelDocument ParseWithCollision(string build, string fileName, ThpsPsxLevelCatalog.Entry? park)
    {
        var found = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(found is null, $"The original {build} disc files are unavailable.");
        var source = new FileSystemAssetSource(found!);
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = Path.GetFileNameWithoutExtension(fileName),
            SourceKind = ModelSourceKind.Psx,
            ThpsPsxLevel = park,
            IncludeLevelObjects = false,
            IncludeCollisionOverlay = true,
            CancellationToken = TestContext.Current.CancellationToken
        });
    }

    private static PsxCollisionFlagsRenderMetadata[] CollisionMetadata(ModelDocument document)
    {
        var overlay = Assert.Single(document.Meshes, static mesh => mesh.Name == "collision_overlay");
        var metadata = overlay.Primitives
            .Select(static primitive => Assert.Single(primitive.NativeMetadata.OfType<PsxCollisionFlagsRenderMetadata>()))
            .ToArray();
        Assert.NotEmpty(metadata);
        return metadata;
    }

    private static ModelDocument CreateDocument(PsxMeshFile level, bool parkBound)
    {
        return ModelDocument.CreateNative("skware", ModelSourceKind.Psx,
            new PsxNativeSource(level, static _ => null, null)
            {
                ThpsPsxLevel = parkBound
                    ? new ThpsPsxLevelCatalog.Entry(0, "Warehouse", "Woodland Hills", "skware.psx", "skware_t.trg",
                        "skware_o.psx", "skware_l.psx", "levsel0.bmp", "load_war.bmp")
                    {
                        SourceExecutable = ThpsPsxLevelCatalog.Thps2ExecutableName
                    }
                    : null
            });
    }

    /// <summary>One drawn wall triangle (0x0190) and one undrawn air-guide quad (0x0240).</summary>
    private static PsxMeshFile CreateLevel()
    {
        var mesh = new PsxMesh
        {
            Vertices =
            [
                new PsxVertex { X = 0f, Y = 0f, Z = 0f },
                new PsxVertex { X = 1f, Y = 0f, Z = 0f },
                new PsxVertex { X = 0f, Y = 1f, Z = 0f },
                new PsxVertex { X = 1f, Y = 1f, Z = 0f }
            ],
            Normals = [],
            Faces = [new PsxFace { CollisionFlags = 0x0190, Index0 = 0, Index1 = 1, Index2 = 2 }],
            InvisibleFaces =
            [
                new PsxFace
                {
                    Flags = 0x0080,
                    CollisionFlags = 0x0240,
                    IsQuad = true,
                    Index0 = 0,
                    Index1 = 1,
                    Index2 = 2,
                    Index3 = 3
                }
            ],
            FaceReadInfos = [AcceptedFace(0, 0x0000), AcceptedFace(1, 0x0080)]
        };
        return new PsxMeshFile
        {
            Version = 0x06,
            Objects = [new PsxMeshObject { MeshIndex = 0 }],
            Meshes = [mesh],
            MeshNameHashes = [0],
            TextureHashes = [],
            ScaleDivisor = 1f,
            TranslationDivisor = 1f
        };
    }

    private static PsxFaceReadInfo AcceptedFace(int rawFaceIndex, ushort flags)
    {
        return new PsxFaceReadInfo
        {
            RawFaceIndex = rawFaceIndex,
            Offset = 0,
            Flags = flags,
            Length = 20,
            BytesConsumed = 20,
            UnderreadBytes = 0,
            OverreadBytes = 0,
            IsLengthAligned = true,
            IsAccepted = true,
            AcceptedFaceIndex = rawFaceIndex
        };
    }

    private static JsonDocument ReadGlbJson(byte[] glb)
    {
        using var stream = new MemoryStream(glb, false);
        using var reader = new BinaryReader(stream);
        Assert.Equal(0x46546C67u, reader.ReadUInt32());
        Assert.Equal(2u, reader.ReadUInt32());
        reader.ReadUInt32();
        var jsonLength = reader.ReadUInt32();
        Assert.Equal(0x4E4F534Au, reader.ReadUInt32());
        return JsonDocument.Parse(reader.ReadBytes(checked((int)jsonLength)));
    }
}
