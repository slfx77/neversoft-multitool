using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.XbxScene;

public sealed class NextGenXenSkinTests(TestPaths paths)
{
    private const string P8X360 = "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";
    private const string PgX360 = "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)";
    private const int Scene = 0x48;
    private const int Mesh = Scene + 0x100;
    private const int AttributeBlock = Scene + 0x300;
    private const int IndexBlock = Scene + 0x380;
    private const int Descriptor = Scene + 0x400;

    [Fact]
    public void ExactLaterXenSkin_DecodesClassOrderedPaletteWeights()
    {
        var data = BuildSkin();

        Assert.True(NextGenSceneFile.IsLaterXenSkin("character.skin.xen", data));
        Assert.False(NextGenSceneFile.IsLaterXenSkin("character.skin.ps3", data));
        Assert.False(NextGenSceneFile.IsThawXenSkin("character.skin.xen", data));

        var strict = NextGenSceneFile.ParseLaterXenSkin("character.skin.xen", data);
        Assert.Equal(XbxNativeSkinProfile.LaterXen, strict.NativeSkinProfile);
        Assert.True(Assert.Single(strict.Sectors).IsSkinned);
        var mesh = Assert.Single(Assert.Single(strict.Sectors).Meshes);
        Assert.Equal(3, mesh.SourceVertexBatchCount);
        Assert.Equal([0, 1, 2, 3, 4, 5], mesh.FaceIndices);

        AssertInfluence(mesh.Vertices[0], 1, 0, 0, 1f, 0f, 0f);
        Assert.True(mesh.Vertices[0].HasColor);
        Assert.Equal(new Vector4(16 / 255f, 32 / 255f, 48 / 255f, 1f),
            mesh.Vertices[0].Color);
        AssertInfluence(
            mesh.Vertices[2],
            2,
            3,
            0,
            45535f / 65535f,
            20000f / 65535f,
            0f);
        AssertInfluence(
            mesh.Vertices[4],
            4,
            5,
            6,
            30000f / 65535f,
            20000f / 65535f,
            15535f / 65535f);
        Assert.Equal(new Vector2(4.25f, 4.5f), mesh.Vertices[4].TexCoord);

        // The generic recovery reader remains explicitly rigid even over the same
        // bytes; only the strict filename+layout contract publishes provenance.
        var generic = NextGenSceneFile.Parse(data);
        Assert.Equal(XbxNativeSkinProfile.None, generic.NativeSkinProfile);
        Assert.False(Assert.Single(generic.Sectors).IsSkinned);
        var genericMesh = Assert.Single(Assert.Single(generic.Sectors).Meshes);
        Assert.True(genericMesh.Vertices[0].HasColor);
        Assert.Equal(mesh.Vertices[0].Color, genericMesh.Vertices[0].Color);
    }

    [Fact]
    public void SharedAssetRouter_SeparatesStrictSkinFromGenericLaterViewing()
    {
        var data = BuildSkin();

        var exact = NextGenSceneAssetRouter.Parse("character.skin.xen", data);
        Assert.True(exact.IsExactLaterXenSkin);
        Assert.False(exact.IsExactThawXenSkin);
        Assert.Equal("Xbox 360 (Project 8/Proving Ground)", exact.DisplayFormat);
        Assert.Equal(XbxNativeSkinProfile.LaterXen, exact.Scene.NativeSkinProfile);

        var generic = NextGenSceneAssetRouter.Parse("character.mdl.xen", data);
        Assert.False(generic.IsExactLaterXenSkin);
        Assert.False(generic.IsExactThawXenSkin);
        Assert.Equal("Xbox 360 (Project 8/Proving Ground)", generic.DisplayFormat);
        Assert.Equal(XbxNativeSkinProfile.None, generic.Scene.NativeSkinProfile);

        // A broken strict attribute contract falls through only to rigid viewing.
        var malformed = BuildSkin();
        WriteUInt32(malformed, Mesh + 0x4C, 23);
        var recovered = NextGenSceneAssetRouter.Parse("character.skin.xen", malformed);
        Assert.False(recovered.IsExactLaterXenSkin);
        Assert.Equal(XbxNativeSkinProfile.None, recovered.Scene.NativeSkinProfile);
    }

    [Fact]
    public void ExactLaterPs3Skin_DecodesNativeWeightsAndAcceptsRawAttributeOffsetZero()
    {
        var data = BuildSkin();
        // PS3 keeps the later declarations in the second platform pair.
        data[Mesh + 0x1A] = 0x08;
        data[Mesh + 0x1B] = 0xFE;
        data[Mesh + 0x1E] = 0x24;
        data[Mesh + 0x1F] = 0x20;
        var sourceVram = BuildPs3Vram(data);
        var vram = new byte[sourceVram.Length];
        sourceVram.AsSpan(0x300, 48).CopyTo(vram);
        sourceVram.AsSpan(0x380, 14).CopyTo(vram.AsSpan(0x380));
        WriteUInt32(data, Mesh + 0x40, 0);

        Assert.True(NextGenSceneFile.IsLaterPs3Skin("character.skin.ps3", data, vram));
        Assert.False(NextGenSceneFile.IsLaterPs3Skin("character.skin.xen", data, vram));

        var scene = NextGenSceneFile.ParseLaterPs3Skin("character.skin.ps3", data, vram);
        Assert.Equal(XbxNativeSkinProfile.LaterPs3, scene.NativeSkinProfile);
        Assert.True(Assert.Single(scene.Sectors).IsSkinned);
        var mesh = Assert.Single(Assert.Single(scene.Sectors).Meshes);
        Assert.Equal(3, mesh.SourceVertexBatchCount);
        Assert.Equal([0, 1, 2, 3, 4, 5], mesh.FaceIndices);
        AssertInfluence(mesh.Vertices[0], 1, 0, 0, 1f, 0f, 0f);
        AssertInfluence(
            mesh.Vertices[4],
            4,
            5,
            6,
            30000f / 65535f,
            20000f / 65535f,
            15535f / 65535f);
        Assert.Equal(new Vector2(4.25f, 4.5f), mesh.Vertices[4].TexCoord);
        Assert.All(mesh.Vertices, static vertex => Assert.True(vertex.HasColor));
    }

    [Fact]
    public void ExactLaterPs3Skin_RejectsUnprovenRawIndexOffsetZero()
    {
        var data = BuildSkin();
        data[Mesh + 0x1E] = 0x24;
        data[Mesh + 0x1F] = 0x20;
        WriteUInt32(data, Mesh + 0x5C, 0);
        var vram = BuildPs3Vram(data);

        // Make offset zero look like a completely valid in-range strip. The
        // structural gate must still reject it: unlike attribute offset zero,
        // no exact P8 PS3 index allocation starts at byte zero.
        CopyIndexStrip(vram, 0);

        Assert.False(NextGenSceneFile.IsLaterPs3Skin("character.skin.ps3", data, vram));
        Assert.Throws<InvalidDataException>(() =>
            NextGenSceneFile.ParseLaterPs3Skin("character.skin.ps3", data, vram));
        Assert.Throws<InvalidDataException>(() =>
            NextGenSceneAssetRouter.Parse("character.skin.ps3", data, _ => vram));
    }

    [Fact]
    public void ExactLaterXenSkin_WithoutRigMatchesGenericRigidGlbBytes()
    {
        var data = BuildSkin();
        var exact = NextGenSceneFile.ParseLaterXenSkin("character.skin.xen", data);
        var generic = NextGenSceneFile.Parse(data);

        Assert.Equal(ExportRigid(generic), ExportRigid(exact));
    }

    [Fact]
    public void LaterAttributeColor_IsOptionalAndIndependentOfUvRecovery()
    {
        var withoutColor = BuildSkin();
        // Offset 36 still fits this stride, but in the real P8 population it
        // aliases UV half-floats rather than defining a second color layout.
        withoutColor[Mesh + 0x1B] = 0x24;
        var exact = NextGenSceneFile.ParseLaterXenSkin("character.skin.xen", withoutColor);
        var exactVertices = Assert.Single(Assert.Single(exact.Sectors).Meshes).Vertices;
        Assert.All(exactVertices, static vertex =>
        {
            Assert.False(vertex.HasColor);
            Assert.Equal(Vector4.One, vertex.Color);
        });
        Assert.Equal(new Vector2(0.25f, 0.5f), exactVertices[0].TexCoord);

        var withoutUv = BuildSkin();
        withoutUv[Mesh + 0x1A] = 0;
        var recovered = NextGenSceneFile.Parse(withoutUv);
        var first = Assert.Single(Assert.Single(recovered.Sectors).Meshes).Vertices[0];
        Assert.Equal(Vector2.Zero, first.TexCoord);
        Assert.True(first.HasColor);
        Assert.Equal(new Vector4(16 / 255f, 32 / 255f, 48 / 255f, 1f), first.Color);

        foreach (var sentinelU in new ushort[] { ushort.MaxValue, 0x00FF })
        {
            var sentinelUv = BuildSkin();
            WriteUInt16(
                sentinelUv,
                AttributeBlock + 0x20 + 4,
                sentinelU);
            WriteUInt16(
                sentinelUv,
                AttributeBlock + 0x20 + 6,
                ushort.MaxValue);
            var exactWithSentinel = NextGenSceneFile.ParseLaterXenSkin(
                "character.skin.xen", sentinelUv);
            var sentinelVertices = Assert.Single(
                Assert.Single(exactWithSentinel.Sectors).Meshes).Vertices;
            Assert.Equal(Vector2.Zero, sentinelVertices[0].TexCoord);
            Assert.Equal(new Vector2(1.25f, 1.5f), sentinelVertices[1].TexCoord);
            Assert.All(sentinelVertices, static vertex => Assert.True(vertex.HasColor));
        }

        var unknownNonFiniteUv = BuildSkin();
        WriteUInt16(
            unknownNonFiniteUv,
            AttributeBlock + 0x20 + 4,
            BitConverter.HalfToUInt16Bits(Half.PositiveInfinity));
        Assert.Throws<InvalidDataException>(() => NextGenSceneFile.ParseLaterXenSkin(
            "character.skin.xen", unknownNonFiniteUv));

        var genericWithBadUv = NextGenSceneFile.Parse(unknownNonFiniteUv);
        var recoveredVertices = Assert.Single(
            Assert.Single(genericWithBadUv.Sectors).Meshes).Vertices;
        Assert.All(recoveredVertices, static vertex => Assert.Equal(Vector2.Zero, vertex.TexCoord));
        Assert.All(recoveredVertices, static vertex => Assert.True(vertex.HasColor));
    }

    [Fact]
    public void ExactLaterXenSkin_AcceptsOnlyCanonicalAbsentAttributeRecord()
    {
        var data = BuildSkin();
        WriteUInt32(data, Mesh + 0x40, uint.MaxValue);
        WriteUInt32(data, Mesh + 0x4C, 0);
        data[Mesh + 0x5A] = 0;
        data[Mesh + 0x1A] = 0;
        data[Mesh + 0x1B] = 0;

        var scene = NextGenSceneFile.ParseLaterXenSkin("character.skin.xen", data);
        var vertices = Assert.Single(Assert.Single(scene.Sectors).Meshes).Vertices;
        Assert.All(vertices, static vertex =>
        {
            Assert.True(vertex.HasSkinData);
            Assert.Equal(Vector2.Zero, vertex.TexCoord);
            Assert.False(vertex.HasColor);
        });
    }

    [Theory]
    [InlineData(1, 4, 65530)]
    [InlineData(2, 0, 65534)]
    [InlineData(3, 0, 65533)]
    [InlineData(3, 26214, 39321)]
    [InlineData(3, 13106, 39320)]
    public void ExactLaterXenSkin_AcceptsObservedWeightQuantizationEndpoints(
        int influenceClass,
        ushort firstLane,
        ushort secondLane)
    {
        var data = BuildSkin();
        var vertex = influenceClass switch
        {
            1 => Descriptor + 0x30,
            2 => Descriptor + 0x80,
            3 => Descriptor + 0xD0,
            _ => throw new ArgumentOutOfRangeException(nameof(influenceClass))
        };
        WriteUInt16(data, vertex + 0x0C, firstLane);
        WriteUInt16(data, vertex + 0x0E, secondLane);

        var scene = NextGenSceneFile.ParseLaterXenSkin("character.skin.xen", data);
        Assert.Equal(6, Assert.Single(Assert.Single(scene.Sectors).Meshes).Vertices.Length);
    }

    [Fact]
    public void SharedAssetRouter_P8Ps3RequiresVramEvenWhenInlineBytesLookValid()
    {
        var data = BuildSkin();
        // P8 PS3 moves the same merged-space UV/color offsets to +1E/+1F.
        // Keep the platform's real +1A/+1B values here so this cannot pass by
        // accidentally reusing the Xbox declaration slots.
        data[Mesh + 0x1A] = 0x08;
        data[Mesh + 0x1B] = 0xFE;
        data[Mesh + 0x1E] = 0x24;
        data[Mesh + 0x1F] = 0x20;
        var vram = BuildPs3Vram(data);
        string? requestedCompanion = null;

        var p8 = NextGenSceneAssetRouter.Parse(
            "character.skin.ps3",
            data,
            name =>
            {
                requestedCompanion = name;
                return vram;
            });
        Assert.Equal("character.skiv.ps3", requestedCompanion);
        Assert.True(p8.IsExactLaterPs3Skin);
        Assert.False(p8.IsExactThawXenSkin);
        Assert.False(p8.IsExactLaterXenSkin);
        Assert.Equal("PS3 (Project 8)", p8.DisplayFormat);
        Assert.Equal(XbxNativeSkinProfile.LaterPs3, p8.Scene.NativeSkinProfile);
        Assert.Equal(2, p8.Scene.TotalTriangles);
        var first = Assert.Single(Assert.Single(p8.Scene.Sectors).Meshes).Vertices[0];
        Assert.True(first.HasSkinData);
        Assert.Equal(new Vector2(0.25f, 0.5f), first.TexCoord);
        Assert.True(first.HasColor);
        Assert.Equal(new Vector4(16 / 255f, 32 / 255f, 48 / 255f, 1f), first.Color);

        // The scene deliberately retains a valid inline Xbox-style index block.
        // Missing the PS3 twin must therefore fail at the router, not silently
        // reinterpret that coincidental scene data as the PS3 payload.
        Assert.Equal(2, NextGenSceneFile.Parse(data).TotalTriangles);
        var missing = Assert.Throws<InvalidDataException>(() =>
            NextGenSceneAssetRouter.Parse("character.skin.ps3", data, _ => null));
        Assert.Contains("character.skiv.ps3", missing.Message);
        Assert.Throws<InvalidDataException>(() =>
            NextGenSceneAssetRouter.Parse("character.skin.ps3", data));
    }

    [Fact]
    public void SharedAssetRouter_PathBearingArchiveEntryUsesItsExactDirectoryVram()
    {
        var data = BuildSkin();
        data[Mesh + 0x1A] = 0x08;
        data[Mesh + 0x1B] = 0xFE;
        data[Mesh + 0x1E] = 0x24;
        data[Mesh + 0x1F] = 0x20;
        var vram = BuildPs3Vram(data);
        var (wadPath, tempDir) =
            ArchiveAssetSourceTests.BuildWadOnDisk(
                ("models/animals/character.skin.ps3", data),
                ("models/animals/character.skiv.ps3", vram),
                ("models/other/character.skiv.ps3", [0xFF]));
        ArchiveAssetBackend? backend = null;

        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var entry = backend.FindByPath("models/animals/character.skin.ps3");
            Assert.NotNull(entry);
            var source = new ArchiveAssetSource(backend, entry);
            Assert.Equal("models/animals/character.skin.ps3", source.EntryName);

            var route = NextGenSceneAssetRouter.Parse(
                source.EntryName,
                source.ReadBytes(),
                source);

            Assert.True(route.IsExactLaterPs3Skin);
            Assert.Equal("PS3 (Project 8)", route.DisplayFormat);
            var first = Assert.Single(Assert.Single(route.Scene.Sectors).Meshes).Vertices[0];
            Assert.Equal(new Vector2(0.25f, 0.5f), first.TexCoord);
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void SharedAssetRouter_PathBearingArchiveEntryRejectsUniqueRemoteVram()
    {
        var data = BuildSkin();
        data[Mesh + 0x1A] = 0x08;
        data[Mesh + 0x1B] = 0xFE;
        data[Mesh + 0x1E] = 0x24;
        data[Mesh + 0x1F] = 0x20;
        var vram = BuildPs3Vram(data);
        var (wadPath, tempDir) =
            ArchiveAssetSourceTests.BuildWadOnDisk(
                ("models/animals/character.skin.ps3", data),
                ("models/other/character.skiv.ps3", vram));
        ArchiveAssetBackend? backend = null;

        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var entry = backend.FindByPath("models/animals/character.skin.ps3");
            Assert.NotNull(entry);
            var source = new ArchiveAssetSource(backend, entry);

            var error = Assert.Throws<InvalidDataException>(() =>
                NextGenSceneAssetRouter.Parse(source.EntryName, source.ReadBytes(), source));

            Assert.Contains("character.skiv.ps3", error.Message);
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void SharedAssetRouter_PgPs3RemainsRejectedWithVramCompanion()
    {
        var vram = BuildPs3Vram(BuildSkin());
        // The long descriptor is exclusive to PG PS3. Supplying its companion
        // must still reach the established unreadable-topology refusal.
        var pg = BuildSkin();
        WriteUInt32(pg, Descriptor + 0x38, 0xFACEF000);
        WriteUInt32(pg, Descriptor + 0x3C, 0xFACEF001);
        var rejected = Assert.Throws<InvalidDataException>(() =>
            NextGenSceneAssetRouter.Parse("character.skin.ps3", pg, _ => vram));
        Assert.Contains("Proving Ground", rejected.Message);
    }

    [Theory]
    [InlineData("table")]
    [InlineData("descriptor")]
    [InlineData("inline")]
    [InlineData("group count")]
    [InlineData("slot 3")]
    [InlineData("class 1 palette")]
    [InlineData("class 2 palette")]
    [InlineData("class 1")]
    [InlineData("class 2")]
    [InlineData("class 2 order")]
    [InlineData("class 2 short sum")]
    [InlineData("class 3")]
    [InlineData("class 3 first dominance")]
    [InlineData("class 3 residual dominance")]
    [InlineData("class 3 residual reversal")]
    [InlineData("class 3 empty secondary")]
    [InlineData("attribute pointer")]
    [InlineData("attribute size")]
    [InlineData("attribute stride")]
    [InlineData("uv declaration")]
    [InlineData("index")]
    [InlineData("index pointer zero")]
    [InlineData("radius zero")]
    [InlineData("radius negative")]
    [InlineData("radius nan")]
    [InlineData("radius positive infinity")]
    [InlineData("radius negative infinity")]
    [InlineData("centre nan")]
    [InlineData("centre infinity")]
    public void ExactLaterXenSkin_RejectsMalformedProfile(string mutation)
    {
        var data = BuildSkin();
        switch (mutation)
        {
            case "table": WriteUInt32(data, Scene + 0x80, 0x7FFFFFF0); break;
            case "descriptor": WriteUInt32(data, Descriptor, 0); break;
            case "inline": WriteUInt32(data, Mesh + 0x60, uint.MaxValue); break;
            case "group count": WriteUInt32(data, Descriptor + 0x1C, 0); break;
            case "slot 3": data[Descriptor + 0x27] = 9; break;
            case "class 1 palette": data[Descriptor + 0x25] = 9; break;
            case "class 2 palette": data[Descriptor + 0x76] = 9; break;
            case "class 1":
                WriteUInt16(data, Descriptor + 0x30 + 0x0C, 1);
                WriteUInt16(data, Descriptor + 0x30 + 0x0E, 65534);
                break;
            case "class 2":
                WriteUInt16(data, Descriptor + 0x80 + 0x0C, ushort.MaxValue);
                WriteUInt16(data, Descriptor + 0x80 + 0x0E, 0);
                break;
            case "class 2 order":
                WriteUInt16(data, Descriptor + 0x80 + 0x0C, 40000);
                WriteUInt16(data, Descriptor + 0x80 + 0x0E, 25535);
                break;
            case "class 2 short sum":
                WriteUInt16(data, Descriptor + 0x80 + 0x0C, 20000);
                WriteUInt16(data, Descriptor + 0x80 + 0x0E, 45533);
                break;
            case "class 3":
                WriteUInt16(data, Descriptor + 0xD0 + 0x0C, 30000);
                WriteUInt16(data, Descriptor + 0xD0 + 0x0E, 0);
                break;
            case "class 3 first dominance":
                WriteUInt16(data, Descriptor + 0xD0 + 0x0C, 40000);
                WriteUInt16(data, Descriptor + 0xD0 + 0x0E, 20000);
                break;
            case "class 3 residual dominance":
                WriteUInt16(data, Descriptor + 0xD0 + 0x0C, 10000);
                WriteUInt16(data, Descriptor + 0xD0 + 0x0E, 20000);
                break;
            case "class 3 residual reversal":
                WriteUInt16(data, Descriptor + 0xD0 + 0x0C, 13106);
                WriteUInt16(data, Descriptor + 0xD0 + 0x0E, 39319);
                break;
            case "class 3 empty secondary":
                WriteUInt16(data, Descriptor + 0xD0 + 0x0C, 0);
                WriteUInt16(data, Descriptor + 0xD0 + 0x0E, ushort.MaxValue);
                break;
            case "attribute pointer": WriteUInt32(data, Mesh + 0x40, uint.MaxValue); break;
            case "attribute size": WriteUInt32(data, Mesh + 0x4C, 23); break;
            case "attribute stride": data[Mesh + 0x5A] = 3; break;
            case "uv declaration": data[Mesh + 0x1A] = 31; break;
            case "index": WriteUInt16(data, IndexBlock + 0x20, 6); break;
            case "index pointer zero":
                WriteUInt32(data, Mesh + 0x5C, 0);
                CopyIndexStrip(data, Scene + 0x20);
                break;
            case "radius zero": WriteSingle(data, Mesh + 0x0C, 0f); break;
            case "radius negative": WriteSingle(data, Mesh + 0x0C, -1f); break;
            case "radius nan": WriteSingle(data, Mesh + 0x0C, float.NaN); break;
            case "radius positive infinity":
                WriteSingle(data, Mesh + 0x0C, float.PositiveInfinity);
                break;
            case "radius negative infinity":
                WriteSingle(data, Mesh + 0x0C, float.NegativeInfinity);
                break;
            case "centre nan": WriteSingle(data, Mesh, float.NaN); break;
            case "centre infinity": WriteSingle(data, Mesh + 4, float.PositiveInfinity); break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        Assert.False(NextGenSceneFile.IsLaterXenSkin("character.skin.xen", data));
        Assert.Throws<InvalidDataException>(() =>
            NextGenSceneFile.ParseLaterXenSkin("character.skin.xen", data));

        if (mutation == "index pointer zero")
        {
            var recovered = NextGenSceneAssetRouter.Parse("character.skin.xen", data);
            Assert.False(recovered.IsExactLaterXenSkin);
            Assert.Equal(2, recovered.Scene.TotalTriangles);
        }
    }

    [CorpusTheory]
    [InlineData(P8X360, 790, 3380, 1_017_213, 73_876, 3332, 1_009_747)]
    [InlineData(PgX360, 716, 3229, 1_199_803, 102_268, 1229, 570_268)]
    public void P8AndPgX360_RecognizedSkinCorpusPassesExactNativeContract(
        string build,
        int expectedFiles,
        long expectedMeshes,
        long expectedVertices,
        long expectedBatches,
        long expectedColorMeshes,
        long expectedColorVertices)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        AssertCorpus(
            build,
            expectedFiles,
            expectedMeshes,
            expectedVertices,
            expectedBatches,
            expectedColorMeshes,
            expectedColorVertices);
    }

    [CorpusFact]
    public void ProjectEightPs3_AllPairedSkinsPassExactNativeContract()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        const string build = "Tony Hawk's Project 8 (2006-10-6, PS3 - Final)";
        var files = 0;
        long meshes = 0;
        long vertices = 0;
        long batches = 0;
        long triangles = 0;
        long exportedTriangles = 0;
        long colorMeshes = 0;
        long colorVertices = 0;
        var maxPositiveJoint = -1;
        var rejectionReasons = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var path in paths.FindSampleFiles(build, "*.skin.ps3")
                     .Order(StringComparer.OrdinalIgnoreCase))
        {
            var companion = Path.Combine(
                Path.GetDirectoryName(path)!,
                NextGenSceneFile.GetVramCompanionName(Path.GetFileName(path))!);
            if (!File.Exists(companion))
            {
                continue;
            }

            NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene scene;
            try
            {
                scene = NextGenSceneFile.ParseLaterPs3Skin(
                    Path.GetFileName(path),
                    File.ReadAllBytes(path),
                    File.ReadAllBytes(companion));
            }
            catch (InvalidDataException ex)
            {
                rejectionReasons.TryGetValue(ex.Message, out var count);
                rejectionReasons[ex.Message] = count + 1;
                continue;
            }

            files++;
            Assert.Equal(XbxNativeSkinProfile.LaterPs3, scene.NativeSkinProfile);
            Assert.All(scene.Sectors, static sector => Assert.True(sector.IsSkinned));
            var parsedMeshes = scene.Sectors.SelectMany(static sector => sector.Meshes).ToArray();
            Assert.All(parsedMeshes, static mesh =>
            {
                Assert.NotEmpty(mesh.FaceIndices);
                Assert.True(mesh.SourceVertexBatchCount > 0);
                Assert.All(mesh.Vertices, static vertex => Assert.True(vertex.HasSkinData));
            });
            foreach (var mesh in parsedMeshes)
            {
                foreach (var vertex in mesh.Vertices)
                {
                    if (vertex.BoneWeight0 > 0f)
                    {
                        maxPositiveJoint = Math.Max(maxPositiveJoint, vertex.BoneIndex0);
                    }

                    if (vertex.BoneWeight1 > 0f)
                    {
                        maxPositiveJoint = Math.Max(maxPositiveJoint, vertex.BoneIndex1);
                    }

                    if (vertex.BoneWeight2 > 0f)
                    {
                        maxPositiveJoint = Math.Max(maxPositiveJoint, vertex.BoneIndex2);
                    }

                    if (vertex.BoneWeight3 > 0f)
                    {
                        maxPositiveJoint = Math.Max(maxPositiveJoint, vertex.BoneIndex3);
                    }
                }

                var hasColor = mesh.Vertices[0].HasColor;
                Assert.All(mesh.Vertices, vertex => Assert.Equal(hasColor, vertex.HasColor));
                if (!hasColor)
                {
                    continue;
                }

                colorMeshes++;
                colorVertices += mesh.Vertices.Length;
            }

            meshes += parsedMeshes.Length;
            vertices += parsedMeshes.Sum(static mesh => mesh.Vertices.Length);
            batches += parsedMeshes.Sum(static mesh => mesh.SourceVertexBatchCount);
            triangles += scene.TotalTriangles;

            var document = new ModelDocument
            {
                Name = Path.GetFileNameWithoutExtension(path),
                SourceKind = ModelSourceKind.XbxScene
            };
            XbxGeometryWriter.PopulateXbxScene(document, scene, null);
            exportedTriangles += document.TriangleCount;
        }

        var matches = files == 615
                      && meshes == 1719
                      && vertices == 482_480
                      && batches == 33_855
                      && triangles == 653_929
                      && exportedTriangles == 653_648
                      && maxPositiveJoint == 88
                      && colorMeshes == 1710
                      && colorVertices == 481_499;
        var rejectionSummary = string.Join(
            "; ",
            rejectionReasons.OrderByDescending(static pair => pair.Value)
                .ThenBy(static pair => pair.Key, StringComparer.Ordinal)
                .Take(20)
                .Select(static pair => $"{pair.Value}x {pair.Key}"));
        Assert.True(matches,
            "P8 PS3 actual files/meshes/vertices/batches/rawTriangles/exportedTriangles/" +
            "maxJoint/colorMeshes/colorVertices = " +
            $"{files}/{meshes}/{vertices}/{batches}/{triangles}/{exportedTriangles}/{maxPositiveJoint}/" +
            $"{colorMeshes}/{colorVertices}; " +
            $"rejections: {rejectionSummary}");
    }

    [CorpusFact]
    public void PgRiggerIntro_ProvesSameStemRigIsOutOfRangeOnEmittedCorners()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var root = Path.Combine(paths.SampleBuildsDir!, PgX360);
        var directory = Path.Combine(
            root, "DATA", "COMPRESSED", "CUTSCENES", "riggerintro_main.pak");
        var skinPath = Path.Combine(directory, "cutscene.skin.xen");
        var rigPath = Path.Combine(directory, "cutscene.ske.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(rigPath),
            "Proving Ground riggerintro fixtures are unavailable");

        var scene = NextGenSceneFile.ParseLaterXenSkin(
            Path.GetFileName(skinPath), File.ReadAllBytes(skinPath));
        var rig = NextGenSkeletonFile.Parse(File.ReadAllBytes(rigPath));
        Assert.Equal(104, rig.Bones.Length);

        var outOfRangeVertices = 0;
        var outOfRangeCorners = 0;
        foreach (var mesh in scene.Sectors.SelectMany(static sector => sector.Meshes))
        {
            outOfRangeVertices += mesh.Vertices.Count(HasPositiveJoint104);
            outOfRangeCorners += mesh.FaceIndices.Count(index => HasPositiveJoint104(mesh.Vertices[index]));
        }

        Assert.Equal(4646, scene.TotalVertices);
        Assert.Equal(11, outOfRangeVertices);
        Assert.Equal(65, outOfRangeCorners);

        static bool HasPositiveJoint104(XbxVertex vertex)
        {
            return vertex is { BoneIndex0: 104, BoneWeight0: > 0f }
                   || vertex is { BoneIndex1: 104, BoneWeight1: > 0f }
                   || vertex is { BoneIndex2: 104, BoneWeight2: > 0f }
                   || vertex is { BoneIndex3: 104, BoneWeight3: > 0f };
        }
    }

    private void AssertCorpus(
        string build,
        int expectedFiles,
        long expectedMeshes,
        long expectedVertices,
        long expectedBatches,
        long expectedColorMeshes,
        long expectedColorVertices)
    {
        var files = 0;
        long meshes = 0;
        long vertices = 0;
        long batches = 0;
        long colorMeshes = 0;
        long colorVertices = 0;
        var rejectionReasons = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var path in paths.FindSampleFiles(build, "*.skin.xen"))
        {
            var data = File.ReadAllBytes(path);
            if (!NextGenSceneFile.IsNextGenScene(data))
            {
                continue;
            }

            NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene scene;
            try
            {
                scene = NextGenSceneFile.ParseLaterXenSkin(Path.GetFileName(path), data);
            }
            catch (InvalidDataException ex)
            {
                rejectionReasons.TryGetValue(ex.Message, out var count);
                rejectionReasons[ex.Message] = count + 1;
                continue;
            }

            files++;
            Assert.Equal(XbxNativeSkinProfile.LaterXen, scene.NativeSkinProfile);
            Assert.All(scene.Sectors, static sector => Assert.True(sector.IsSkinned));
            var parsedMeshes = scene.Sectors.SelectMany(static sector => sector.Meshes).ToArray();
            Assert.All(parsedMeshes, static mesh =>
            {
                Assert.NotEmpty(mesh.FaceIndices);
                Assert.True(mesh.SourceVertexBatchCount > 0);
                Assert.All(mesh.Vertices, static vertex => Assert.True(vertex.HasSkinData));
            });
            foreach (var mesh in parsedMeshes)
            {
                var hasColor = mesh.Vertices[0].HasColor;
                Assert.All(mesh.Vertices, vertex => Assert.Equal(hasColor, vertex.HasColor));
                if (!hasColor)
                {
                    continue;
                }

                colorMeshes++;
                colorVertices += mesh.Vertices.Length;
            }

            meshes += parsedMeshes.Length;
            vertices += parsedMeshes.Sum(static mesh => mesh.Vertices.Length);
            batches += parsedMeshes.Sum(static mesh => mesh.SourceVertexBatchCount);
        }

        var matches = files == expectedFiles
                      && meshes == expectedMeshes
                      && vertices == expectedVertices
                      && batches == expectedBatches
                      && colorMeshes == expectedColorMeshes
                      && colorVertices == expectedColorVertices;
        var rejectionSummary = string.Join(
            "; ",
            rejectionReasons.OrderByDescending(static pair => pair.Value)
                .ThenBy(static pair => pair.Key, StringComparer.Ordinal)
                .Take(20)
                .Select(static pair => $"{pair.Value}x {pair.Key}"));
        Assert.True(matches,
            $"{build}: actual files/meshes/vertices/batches/colorMeshes/colorVertices = " +
            $"{files}/{meshes}/{vertices}/{batches}/{colorMeshes}/{colorVertices}; " +
            $"rejections: {rejectionSummary}");
    }

    private static byte[] BuildSkin()
    {
        var data = new byte[0x700];
        for (var offset = 4; offset < 32; offset += 4)
        {
            WriteUInt32(data, offset, 0xFAAABACA);
        }

        WriteUInt32(data, 0x24, 0x20);
        WriteUInt32(data, 0x40, 0xBABEFACE);

        WriteUInt32(data, Scene + 0x4C, 1);
        WriteUInt32(data, Scene + 0x80, 0x100);

        WriteSingle(data, Mesh, 1.5f);
        WriteSingle(data, Mesh + 4, 0.5f);
        WriteSingle(data, Mesh + 8, 0f);
        WriteSingle(data, Mesh + 0x0C, 2f);
        WriteUInt32(data, Mesh + 0x14, 0x12345678);
        data[Mesh + 0x1A] = 0x24;
        data[Mesh + 0x1B] = 0x20;
        WriteUInt16(data, Mesh + 0x24, 7);
        WriteUInt16(data, Mesh + 0x26, 6);
        WriteUInt32(data, Mesh + 0x40, 0x300);
        WriteUInt32(data, Mesh + 0x4C, 48);
        data[Mesh + 0x5A] = 8;
        WriteUInt32(data, Mesh + 0x5C, 0x380);
        WriteUInt32(data, Mesh + 0x60, 0x400);

        for (var vertex = 0; vertex < 6; vertex++)
        {
            var offset = AttributeBlock + 0x20 + vertex * 8;
            data[offset] = 255;
            data[offset + 1] = (byte)(16 + vertex);
            data[offset + 2] = (byte)(32 + vertex);
            data[offset + 3] = (byte)(48 + vertex);
            WriteUInt16(data, offset + 4, BitConverter.HalfToUInt16Bits((Half)(vertex + 0.25f)));
            WriteUInt16(data, offset + 6, BitConverter.HalfToUInt16Bits((Half)(vertex + 0.5f)));
        }

        CopyIndexStrip(data, IndexBlock + 0x20);

        for (var offset = 0; offset < 16; offset += 4)
        {
            WriteUInt32(data, Descriptor + offset, 0xCAFEBAB4);
        }

        WriteUInt32(data, Descriptor + 0x14, 1);
        WriteUInt32(data, Descriptor + 0x18, 1);
        WriteUInt32(data, Descriptor + 0x1C, 1);

        var cursor = Descriptor + 0x20;
        cursor = WriteBatch(data, cursor, [1, 0, 0, 0], 0, 0, ushort.MaxValue);
        cursor = WriteBatch(data, cursor, [2, 3, 0, 0], 2, 20000, 45535);
        _ = WriteBatch(data, cursor, [4, 5, 6, 0], 4, 20000, 30000);
        return data;
    }

    private static byte[] BuildPs3Vram(byte[] data)
    {
        var vram = new byte[0x500];
        data.AsSpan(AttributeBlock + 0x20, 48).CopyTo(vram.AsSpan(0x300));
        data.AsSpan(IndexBlock + 0x20, 14).CopyTo(vram.AsSpan(0x380));
        return vram;
    }

    private static byte[] ExportRigid(
        NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene scene)
    {
        var document = new ModelDocument
        {
            Name = "character",
            SourceKind = ModelSourceKind.XbxScene
        };
        XbxGeometryWriter.PopulateXbxScene(document, scene, null);
        var result = new GltfModelExporter().BuildGlbBytes(document);
        Assert.Equal(2, result.Triangles);
        return Assert.IsType<byte[]>(result.GlbBytes);
    }

    private static void CopyIndexStrip(byte[] data, int offset)
    {
        ushort[] strip = [0, 1, 2, 0x7FFF, 3, 4, 5];
        for (var index = 0; index < strip.Length; index++)
        {
            WriteUInt16(data, offset + index * 2, strip[index]);
        }
    }

    private static int WriteBatch(
        byte[] data,
        int offset,
        byte[] palette,
        int firstVertex,
        ushort firstLane,
        ushort secondLane)
    {
        WriteUInt32(data, offset, 2);
        palette.CopyTo(data, offset + 4);
        // These runtime/fixup words vary across the real corpus and are not part
        // of the skin contract. Deliberately use unrelated values here.
        WriteUInt32(data, offset + 8, (uint)(0x11110000 + firstVertex));
        WriteUInt32(data, offset + 12, (uint)(0x22220000 + firstVertex));
        offset += 16;

        for (var i = 0; i < 2; i++)
        {
            var vertex = firstVertex + i;
            var triangle = vertex < 3 ? 0 : 1;
            var corner = vertex % 3;
            var position = corner switch
            {
                0 => new Vector3(triangle * 2, 0, 0),
                1 => new Vector3(triangle * 2 + 1, 0, 0),
                _ => new Vector3(triangle * 2, 1, 0)
            };
            WriteSingle(data, offset, position.X);
            WriteSingle(data, offset + 4, position.Y);
            WriteSingle(data, offset + 8, position.Z);
            WriteUInt16(data, offset + 0x0C, firstLane);
            WriteUInt16(data, offset + 0x0E, secondLane);
            WriteUInt32(data, offset + 0x10, 511u << 22);
            offset += 32;
        }

        return offset;
    }

    private static void AssertInfluence(
        XbxVertex vertex,
        int joint0,
        int joint1,
        int joint2,
        float weight0,
        float weight1,
        float weight2)
    {
        Assert.True(vertex.HasSkinData);
        Assert.Equal(joint0, vertex.BoneIndex0);
        Assert.Equal(joint1, vertex.BoneIndex1);
        Assert.Equal(joint2, vertex.BoneIndex2);
        Assert.Equal(weight0, vertex.BoneWeight0, 6);
        Assert.Equal(weight1, vertex.BoneWeight1, 6);
        Assert.Equal(weight2, vertex.BoneWeight2, 6);
        Assert.Equal(0f, vertex.BoneWeight3);
    }

    private static void WriteUInt32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);
    }

    private static void WriteUInt16(byte[] data, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(offset), value);
    }

    private static void WriteSingle(byte[] data, int offset, float value)
    {
        WriteUInt32(data, offset, BitConverter.SingleToUInt32Bits(value));
    }
}