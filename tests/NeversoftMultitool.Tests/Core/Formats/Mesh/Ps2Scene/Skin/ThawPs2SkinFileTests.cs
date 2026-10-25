using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using static NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Skin.ThawPs2SkinFileTestHelper;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Skin;

public sealed class ThawPs2SkinFileTests(TestPaths paths)
{
    private const string ThawPs2Build = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";
    private const string ThawPcBuild = "Tony Hawk's American Wasteland (2006-3-1, PC - Final)";
    private const string Thug2Ps2Build = "Tony Hawk's Underground 2 (2004-8-22, PS2 - Final)";

    // ── Detection ──

    [Fact]
    public void IsThawPs2Skin_EmptyData_ReturnsFalse()
    {
        Assert.False(ThawPs2SkinFile.IsThawPs2Skin([]));
        Assert.False(ThawPs2SkinFile.IsThawPs2Skin(new byte[16]));
    }

    [Theory]
    [InlineData(new byte[]
    {
        3, 0, 0, 0, 4, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 128, 63
    })] // (3,4,1) = THPS4
    [InlineData(new byte[]
    {
        5, 0, 0, 0, 6, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 128, 63
    })] // (5,6,1) = THUG
    [InlineData(new byte[]
    {
        6, 0, 0, 0, 6, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0,
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 128, 63
    })] // (6,6,1) = THUG2
    public void IsThawPs2Skin_WithStandardPs2Scene_ReturnsFalse(byte[] data)
    {
        Assert.False(ThawPs2SkinFile.IsThawPs2Skin(data));
    }

    [CorpusFact]
    public void IsThawPs2Skin_WithThawFile_ReturnsTrue()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var file = paths.FindSampleFile(ThawPs2Build, "acc_backpack01.skin.ps2");
        Assert.SkipWhen(file is null, "Test file not found");

        var data = File.ReadAllBytes(file);
        Assert.True(ThawPs2SkinFile.IsThawPs2Skin(data));
    }

    // ── Parsing ──

    [CorpusTheory]
    [InlineData("acc_backpack01.skin.ps2", 1, 168)] // PC: 168 — exact match
    [InlineData("skater_hawk.skin.ps2", 1, 3460)] // PC: 3463 (3 degenerate); unique non-degen: 3460 — exact
    [InlineData("skater_lasek.skin.ps2", 2, 3070)] // PC: 3070 — exact replay parity
    [InlineData("body_f_torso.skin.ps2", 1, 318)] // PC: 318 — exact match
    [InlineData("pro_vallely_head.skin.ps2", 1,
        605)] // PC-only mesh split remains divergent; entry-backed replay improved
    [InlineData("sec_jimbo_xen.skin.ps2", 1, 7088)] // PC: 7094 (6 degenerate); unique non-degen: 7088 — exact
    public void Parse_ThawSkinFile_MatchesPcTriangleCounts(string filename, int minGroups, int expectedTriangles)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var file = paths.FindSampleFile(ThawPs2Build, filename);
        Assert.SkipWhen(file is null, $"Test file not found: {filename}");

        var scene = ThawPs2SkinFile.Parse(file);

        Assert.True(scene.MeshGroups.SelectMany(g => g.Meshes).Count() >= minGroups);
        var totalVerts = scene.MeshGroups.SelectMany(g => g.Meshes).Sum(m => m.Vertices.Length);
        Assert.True(totalVerts > 0, "Scene should have vertices");

        // Target: match PC (.skin.wpc) triangle counts exactly
        // Use dedup set across all meshes, matching the glTF writer's behavior
        var triangles = CountUniqueTriangles(scene.MeshGroups.SelectMany(g => g.Meshes));
        Assert.Equal(expectedTriangles, triangles);
    }

    [CorpusFact]
    public void Parse_SkaterLasek_MatchesPcUniquePositions()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var ps2File = paths.FindSampleFile(ThawPs2Build, "skater_lasek.skin.ps2");
        var pcFile = paths.FindSampleFile(ThawPcBuild, "skater_lasek.skin.wpc");
        Assert.SkipWhen(ps2File is null, "PS2 file not found");
        Assert.SkipWhen(pcFile is null, "PC file not found");

        var ps2Scene = ThawPs2SkinFile.Parse(ps2File);
        var pcScene = ThawSceneFile.Parse(pcFile);

        Assert.Equal(1652, CountUniquePositions(ps2Scene));
        Assert.Equal(CountUniquePositions(pcScene), CountUniquePositions(ps2Scene));
    }

    [CorpusFact]
    public void Parse_SkaterLasek_MatchesPcMaterialPositionCoverage()
    {
        AssertPs2MaterialPositionParity(paths, ThawPs2Build, ThawPcBuild, "skater_lasek");
    }

    [CorpusFact]
    public void DiscoverThawSkeleton_SkaterLasek_FindsThps6Human()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var ps2File = paths.FindSampleFile(ThawPs2Build, "skater_lasek.skin.ps2");
        Assert.SkipWhen(ps2File is null, "PS2 file not found");

        var skeletonPath = ThawSkeletonDiscovery.FindSkeletonPath(ps2File, "skater_lasek", true);

        Assert.NotNull(skeletonPath);
        Assert.EndsWith("thps6_human.ske.ps2", skeletonPath, StringComparison.OrdinalIgnoreCase);
    }

    [CorpusFact]
    public void DiscoverThawSkeleton_ProVallelyHead_FindsLegacyHeadSkeleton()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var ps2File = paths.FindSampleFile(ThawPs2Build, "pro_vallely_head.skin.ps2");
        Assert.SkipWhen(ps2File is null, "PS2 file not found");

        var skeletonPath = ThawSkeletonDiscovery.FindSkeletonPath(ps2File, "pro_vallely_head", true);

        Assert.NotNull(skeletonPath);
        Assert.EndsWith("vallely_head.ske.ps2", skeletonPath, StringComparison.OrdinalIgnoreCase);
    }

    [CorpusFact]
    public void ApplyPcSkinning_SkaterLasek_TransfersSkinDataOntoPs2Vertices()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var ps2File = paths.FindSampleFile(ThawPs2Build, "skater_lasek.skin.ps2");
        var pcFile = paths.FindSampleFile(ThawPcBuild, "skater_lasek.skin.wpc");
        var skeletonFile = paths.FindSampleFile(Thug2Ps2Build, "thps6_human.ske.ps2");
        Assert.SkipWhen(ps2File is null, "PS2 file not found");
        Assert.SkipWhen(pcFile is null, "PC file not found");
        Assert.SkipWhen(skeletonFile is null, "THUG2 human skeleton not found");

        var ps2Scene = ThawPs2SkinFile.Parse(ps2File);
        var pcScene = ThawSceneFile.Parse(pcFile);
        var skeleton = Ps2SkeletonFile.Parse(skeletonFile);
        var transferred = ThawPs2SkinningTransfer.Apply(ps2Scene, pcScene, skeleton);
        var skinnedVertices = transferred.Scene.MeshGroups
            .SelectMany(group => group.Meshes)
            .SelectMany(mesh => mesh.Vertices)
            .Where(vertex => vertex.HasSkinData)
            .ToArray();

        Assert.NotEmpty(skinnedVertices);
        Assert.True(transferred.SkinnedVertexCount >= transferred.TotalVertexCount * 0.95f,
            $"Expected >=95% skinning coverage, got {transferred.SkinnedVertexCount}/{transferred.TotalVertexCount}");
        Assert.All(skinnedVertices.Take(256), vertex =>
        {
            var sum = vertex.BoneWeight0 + vertex.BoneWeight1 + vertex.BoneWeight2;
            Assert.InRange(sum, 0.999f, 1.001f);
            Assert.InRange(vertex.BoneIndex0, 0, skeleton.Bones.Length - 1);
        });
    }

    [CorpusFact]
    public void Parse_SkaterHawk_DocumentsLegacySiblingMaterialSplitDivergence()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var ps2File = paths.FindSampleFile(ThawPs2Build, "skater_hawk.skin.ps2");
        var pcFile = paths.FindSampleFile(ThawPcBuild, "skater_hawk.skin.wpc");
        Assert.SkipWhen(ps2File is null, "PS2 file not found");
        Assert.SkipWhen(pcFile is null, "PC file not found");

        var ps2Scene = ThawPs2SkinFile.Parse(ps2File);
        var pcScene = ThawSceneFile.Parse(pcFile);
        var ps2ByMaterial = BuildPs2PositionMap(ps2Scene);
        var pcByMaterial = BuildPcPositionMap(pcScene);
        var sharedMaterials = ps2ByMaterial.Keys.Intersect(pcByMaterial.Keys).OrderBy(k => k).ToArray();
        var pcOnlyMaterials = pcByMaterial.Keys.Except(ps2ByMaterial.Keys).OrderBy(k => k).ToArray();
        var ps2OnlyMaterials = ps2ByMaterial.Keys.Except(pcByMaterial.Keys).OrderBy(k => k).ToArray();

        foreach (var materialChecksum in sharedMaterials)
        {
            Assert.Equal(0, CountMissingPositions(pcByMaterial[materialChecksum], ps2ByMaterial[materialChecksum]));
        }

        Assert.Equal([0x18717436u, 0x18717444u, 0x4D6C149Eu, 0x9F1F8202u], pcOnlyMaterials);
        Assert.Equal([0x18717437u, 0x18717445u, 0x4D6C149Fu, 0x9F1F8203u], ps2OnlyMaterials);
    }

    [CorpusFact]
    public void Parse_ProVallelyHead_DocumentsPcOnlyMaterialDivergence()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var ps2File = paths.FindSampleFile(ThawPs2Build, "pro_vallely_head.skin.ps2");
        var pcFile = paths.FindSampleFile(ThawPcBuild, "pro_vallely_head.skin.wpc");
        Assert.SkipWhen(ps2File is null, "PS2 file not found");
        Assert.SkipWhen(pcFile is null, "PC file not found");

        var ps2Scene = ThawPs2SkinFile.Parse(ps2File);
        var pcScene = ThawSceneFile.Parse(pcFile);
        var ps2ByMaterial = BuildPs2PositionMap(ps2Scene);
        var pcByMaterial = BuildPcPositionMap(pcScene);
        var combinedPs2Positions = ps2ByMaterial.Values.SelectMany(set => set).ToHashSet();

        Assert.DoesNotContain(ps2Scene.Materials, material => material.Checksum == 0x02EA21B0);
        Assert.Contains(ps2Scene.Materials, material => material.Checksum == 0x488D5A5B);
        Assert.Contains(ps2Scene.Materials, material => material.Checksum == 0xCFF2FEB9);
        Assert.Equal(326, CountUniquePositions(ps2Scene));
        Assert.Equal(400, CountUniquePositions(pcScene));
        Assert.Equal(0, CountMissingPositions(pcByMaterial[0xCFF2FEB9], combinedPs2Positions));
        Assert.Equal(22, CountMissingPositions(pcByMaterial[0x488D5A5B], ps2ByMaterial[0x488D5A5B]));
        Assert.Equal(54, CountMissingPositions(pcByMaterial[0x02EA21B0], new HashSet<Vector3>()));
    }

    [CorpusFact]
    public void Parse_SecJimbo_MatchesPcMaterialPositionCoverage()
    {
        AssertPs2MaterialPositionParity(paths, ThawPs2Build, ThawPcBuild, "sec_jimbo");
    }

    [CorpusFact]
    public void Parse_SecJimboXen_MatchesPcMaterialPositionCoverage()
    {
        AssertPs2MaterialPositionParity(paths, ThawPs2Build, ThawPcBuild, "sec_jimbo_xen");
    }

    [CorpusFact]
    public void Parse_ThawSkinFiles_PopulatesAlphaRefsFromDirectTestRegisters()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var jimboFile = paths.FindSampleFile(ThawPs2Build, "sec_jimbo_xen.skin.ps2");
        var hawkFile = paths.FindSampleFile(ThawPs2Build, "skater_hawk.skin.ps2");
        Assert.SkipWhen(jimboFile is null, "Jimbo file not found");
        Assert.SkipWhen(hawkFile is null, "Hawk file not found");

        var jimboByChecksum = ThawPs2SkinFile.Parse(jimboFile).Materials.ToDictionary(mat => mat.Checksum);
        var hawkByChecksum = ThawPs2SkinFile.Parse(hawkFile).Materials.ToDictionary(mat => mat.Checksum);

        Assert.Equal(1, jimboByChecksum[0x96820C03].AlphaRef);
        Assert.Equal(1, jimboByChecksum[0x8448A70A].AlphaRef);
        Assert.Equal(1, jimboByChecksum[0x4936422A].AlphaRef);
        Assert.Equal(10, jimboByChecksum[0x6C8A2B17].AlphaRef);
        Assert.Equal(10, jimboByChecksum[0x4B685E6C].AlphaRef);

        Assert.Equal(1, hawkByChecksum[0xC9B52576].AlphaRef);
    }

    [CorpusFact]
    public void Parse_AccBackpack01_HasReasonablePositions()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var file = paths.FindSampleFile(ThawPs2Build, "acc_backpack01.skin.ps2");
        Assert.SkipWhen(file is null, "Test file not found");

        var scene = ThawPs2SkinFile.Parse(file);
        var verts = scene.MeshGroups.SelectMany(g => g.Meshes).SelectMany(m => m.Vertices).ToArray();

        // Positions should be in a reasonable range for a character accessory
        foreach (var position in verts.Select(static vertex => vertex.Position))
        {
            Assert.True(Math.Abs(position.X) < 200, $"X position out of range: {position.X}");
            Assert.True(Math.Abs(position.Y) < 200, $"Y position out of range: {position.Y}");
            Assert.True(Math.Abs(position.Z) < 200, $"Z position out of range: {position.Z}");
        }

        // Normals should be unit-length
        foreach (var v in verts.Where(v => v.HasNormal))
        {
            var len = v.Normal.Length();
            Assert.True(len is > 0.9f and < 1.1f, $"Normal not unit length: {len}");
        }
    }

    [CorpusFact]
    public void BatchParse_AllThawSkinFiles_ZeroFailures()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var files = paths.FindSampleFiles(ThawPs2Build, "*.skin.ps2").ToArray();
        Assert.SkipWhen(files.Length == 0, "No .skin.ps2 files found");

        var failures = new List<string>();
        var totalTriangles = 0;

        foreach (var file in files)
        {
            try
            {
                var data = File.ReadAllBytes(file);
                if (!ThawPs2SkinFile.IsThawPs2Skin(data))
                {
                    continue;
                }

                var scene = ThawPs2SkinFile.Parse(data);
                totalTriangles += CountUniqueTriangles(
                    scene.MeshGroups.SelectMany(g => g.Meshes));
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        Assert.True(failures.Count == 0,
            $"{failures.Count} failures:\n{string.Join("\n", failures)}");
        Assert.True(totalTriangles > 208_000,
            $"Expected >208K triangles, got {totalTriangles}");
    }

    [Fact]
    public void CountStripTriangles_RestartVertex_SkipsCurrentTriangleWithoutResettingStrip()
    {
        var verts = new[]
        {
            MakeVertex(0, 0),
            MakeVertex(1, 0),
            MakeVertex(0, 1),
            MakeVertex(2, 0, true),
            MakeVertex(3, 0),
            MakeVertex(2, 1)
        };

        Assert.Equal(3, CountStripTriangles(verts));
    }

    [Fact]
    public void CountStripTriangles_DegenerateTriangles_AreSkipped()
    {
        var verts = new[]
        {
            MakeVertex(0, 0),
            MakeVertex(1, 0),
            MakeVertex(2, 0)
        };

        Assert.Equal(0, CountStripTriangles(verts));
    }

    /// <summary>
    ///     Reads authored GS registers at each DIRECT boundary and binds their exact TEX0 values
    ///     to companion textures, retaining distinct render state and reusing repeated materials.
    /// </summary>
    /// <param name="directCommand">The VIF DIRECT or DIRECTHL opcode.</param>
    [Theory]
    [InlineData(0x50)]
    [InlineData(0x51)]
    public void ParsePakSkin_DirectBoundariesPreserveTextureAndRenderState(int directCommand)
    {
        const ulong firstTex0 = (42UL << 37) | 1;
        const ulong secondTex0 = (42UL << 37) | 2;
        var setups = new (ulong Tex0, ulong Alpha, byte AlphaRef)[]
        {
            (firstTex0, 0x44, 7),
            (secondTex0, 0x22, 13),
            (firstTex0, 0x44, 7)
        };
        var data = CreatePakSkinSetupStream(directCommand, setups);
        var original = data.ToArray();
        var observed = new List<(ulong Tex0, uint Group)>();
        var scene = ThawPs2SkinFile.ParsePakSkin(data, (tex0, group) =>
        {
            observed.Add((tex0, group));
            return tex0 switch
            {
                firstTex0 => 0xAABBCC01u,
                secondTex0 => 0xAABBCC02u,
                _ => 0u
            };
        });

        Assert.Equal(3, observed.Count);
        for (var i = 0; i < setups.Length; i++)
        {
            Assert.Equal((setups[i].Tex0, 0u), observed[i]);
        }

        Assert.Collection(scene.Materials,
            first =>
            {
                Assert.Equal(1u, first.Checksum);
                Assert.Equal(0xAABBCC01u, first.TextureChecksum);
                Assert.Equal(0x44UL, first.RegAlpha);
                Assert.Equal(7, first.AlphaRef);
            },
            second =>
            {
                Assert.Equal(2u, second.Checksum);
                Assert.Equal(0xAABBCC02u, second.TextureChecksum);
                Assert.Equal(0x22UL, second.RegAlpha);
                Assert.Equal(13, second.AlphaRef);
            });
        Assert.Equal(original, data);
    }

    [Theory]
    [InlineData(0x35DF, -1, true)] // Exact allocator pair keeps priority.
    [InlineData(0x35DF, 14, true)] // Exact pair wins even when the layout fallback would reject TBW.
    [InlineData(0x35BF, -1, true)] // Relocated CLUT, unchanged texture layout.
    [InlineData(0x35BF, 14, false)] // Different TBW.
    [InlineData(0x35BF, 20, false)] // Different PSM.
    [InlineData(0x35BF, 26, false)] // Different width.
    [InlineData(0x35BF, 30, false)] // Different height.
    [InlineData(0x35BF, 51, false)] // Different CLUT format.
    [InlineData(0x35BF, 55, false)] // Different CLUT storage mode.
    [InlineData(0x35BF, 56, false)] // Different CLUT offset.
    public void ParsePakSkin_CompanionBindingRequiresMatchingTextureLayout(
        int cbp, int changedBit, bool resolves)
    {
        const uint textureChecksum = 0xAABBCC01;
        var tex0 = CreateIndexedTex0((uint)cbp);
        if (changedBit >= 0)
        {
            tex0 ^= 1UL << changedBit;
        }

        var native = ParseCompanionSkin(tex0, [textureChecksum]);

        Assert.Equal(resolves ? textureChecksum : (uint)cbp,
            Assert.Single(native.Scene.Materials).TextureChecksum);
        Assert.Equal(resolves, Assert.Single(native.Scene.Materials).HasResolvedGsTexture);
    }

    [Fact]
    public void ParsePakSkin_RelocatedClutDoesNotBindAmbiguousReusedTextureAddress()
    {
        const uint relocatedCbp = 0x35BF;
        // The third group reuses the first group's VRAM bank with a different texture.
        var native = ParseCompanionSkin(CreateIndexedTex0(relocatedCbp),
            [0xAABBCC01, 0xAABBCC02, 0xAABBCC03]);

        Assert.Equal(relocatedCbp, Assert.Single(native.Scene.Materials).TextureChecksum);
    }

    [Fact]
    public void BuildPakSkinMaterials_DoesNotCollapseDistinctTex0ValuesThatShareCbp()
    {
        const ulong sharedCbp = 42UL << 37;
        var registers = new[]
        {
            new GsRegisters { Tex0 = sharedCbp | 1, Tex0Cbp = 42, Alpha1 = 0x44, AlphaRef = 12 },
            new GsRegisters { Tex0 = sharedCbp | 2, Tex0Cbp = 42, Alpha1 = 0x44, AlphaRef = 12 },
            new GsRegisters { Tex0 = sharedCbp | 1, Tex0Cbp = 42, Alpha1 = 0x44, AlphaRef = 12 }
        };

        var (materials, setupChecksums) = ThawPs2SkinFile.BuildPakSkinMaterials(
            registers,
            static (tex0, _) => (uint)(tex0 & 0x3FFF) + 0x1000);

        Assert.Equal(2, materials.Count);
        Assert.NotEqual(setupChecksums[0], setupChecksums[1]);
        Assert.Equal(setupChecksums[0], setupChecksums[2]);
        Assert.Equal(new uint[] { 0x1001, 0x1002 },
            materials.Select(static material => material.TextureChecksum));
    }

    [Fact]
    public void BuildPakSkinMaterials_PreservesDistinctRenderStateForTheSameTexture()
    {
        var registers = new[]
        {
            new GsRegisters { Tex0 = 7, Alpha1 = 0x11, AlphaRef = 8 },
            new GsRegisters { Tex0 = 7, Alpha1 = 0x22, AlphaRef = 8 },
            new GsRegisters { Tex0 = 7, Alpha1 = 0x11, AlphaRef = 16 }
        };

        var (materials, setupChecksums) = ThawPs2SkinFile.BuildPakSkinMaterials(
            registers,
            static (_, _) => 0xDEADBEEF);

        Assert.Equal(3, materials.Count);
        Assert.Equal(3, setupChecksums.Distinct().Count());
        Assert.All(materials,
            static material => Assert.Equal(0xDEADBEEFu, material.TextureChecksum));
    }

    [Theory]
    [InlineData(0x06UL)]
    [InlineData(0x1000000000000006UL)]
    public void ParseDirectBlockRegisters_PreservesOrderedWritesAndUnknownVersusZero(ulong tex0Register)
    {
        Ps2GsRegisterWrite[] writes =
        [
            new(tex0Register, 0x2016B7659940AC40), new(0x42, 0x44), new(0x47, 0x5001B),
            new(0x08, 5), new(0x08, 0), new(0x3B, 0x123456789ABCDEF0)
        ];
        var data = CreateGsSetupPacket(writes);
        var original = data.ToArray();

        var registers = ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(data, 0);
        var setup = Assert.IsType<Ps2GsSetupState>(registers.SetupState);

        Assert.True(setup.IsComplete);
        Assert.Equal(writes, setup.Writes);
        Assert.Equal(0x2016B7659940AC40UL, setup.Tex0);
        Assert.Equal(registers.Tex0, setup.Tex0);
        Assert.Equal(0x44UL, setup.Alpha);
        Assert.Equal(0x5001BUL, setup.Test);
        Assert.Equal(0UL, setup.Clamp);
        Assert.Null(setup.Tex1);
        Assert.Equal(1, registers.AlphaRef);
        Assert.Equal(original, data);
    }

    [Fact]
    public void ParseDirectBlockRegisters_DoesNotConsumeWritesBeyondDirectPayload()
    {
        var data = CreateGsSetupPacket([new(0x42, 0x44), new(0x06, 7), new(0x47, 0x5001B)]);
        BinaryPrimitives.WriteUInt16LittleEndian(data, 2); // Tag and first write only.

        var registers = ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(data, 0);
        var setup = Assert.IsType<Ps2GsSetupState>(registers.SetupState);

        Assert.False(setup.IsComplete);
        Assert.Equal(new Ps2GsRegisterWrite(0x42, 0x44), Assert.Single(setup.Writes));
        Assert.Null(setup.Tex0);
        Assert.Null(setup.Test);
        Assert.Equal(0UL, registers.Tex0);
        Assert.Equal(0, registers.AlphaRef);
    }

    [Theory]
    [InlineData(0x14, 1)] // TEX1 filtering, not previously part of the material key.
    [InlineData(0x08, 1)] // CLAMP wrapping.
    [InlineData(0x47, 0x40000)] // TEST depth policy, with the same retained AREF.
    [InlineData(0x3B, 1)] // Even an as-yet uninterpreted register is part of source state.
    public void BuildPakSkinMaterials_PreservesCompleteSetupIdentity(int address, int changedBits)
    {
        Ps2GsRegisterWrite[] writes =
        [
            new(0x06, 7), new(0x42, 0x44), new(0x14, 0x120),
            new(0x08, 5), new(0x47, 0x5001B), new(0x3B, 0)
        ];
        var changed = writes.Select(write => write.Register == (ulong)address
            ? write with { Value = write.Value ^ (ulong)changedBits }
            : write).ToArray();
        GsRegisters[] registers =
        [
            ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(CreateGsSetupPacket(writes), 0),
            ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(CreateGsSetupPacket(changed), 0)
        ];

        var (materials, checksums) = ThawPs2SkinFile.BuildPakSkinMaterials(registers, static (_, _) => 42);

        Assert.Equal(2, materials.Count);
        Assert.NotEqual(checksums[0], checksums[1]);
        Assert.Equal(registers[0].AlphaRef, registers[1].AlphaRef);
        Assert.All(materials, static material => Assert.True(material.HasResolvedGsTexture));
        Assert.Same(registers[1].SetupState, materials[1].GsSetup);
    }

    [Fact]
    public void BuildPakSkinMaterials_ReusesEqualSetupsAtDifferentSourceOffsets()
    {
        var packet = CreateGsSetupPacket([new(0x06, 7), new(0x14, 0xF8000000120), new(0x08, 0)]);
        var prefixed = new byte[packet.Length + 16];
        packet.CopyTo(prefixed, 16);
        var first = ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(packet, 0);
        var second = ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(prefixed, 16);

        var (materials, checksums) = ThawPs2SkinFile.BuildPakSkinMaterials([first, second]);

        Assert.Single(materials);
        Assert.Equal(checksums[0], checksums[1]);
        Assert.Equal(first.SetupState, second.SetupState);
        Assert.Equal(first.SetupState!.GetHashCode(), second.SetupState!.GetHashCode());
        Assert.Equal(0xF8000000120UL, second.SetupState.Tex1);
        Assert.Equal(16, second.SetupState.DirectOffset);
        Assert.False(materials[0].HasResolvedGsTexture);
    }

    [Fact]
    public void GsSetupState_OwnsWritesAndDistinguishesIncompletePackets()
    {
        Ps2GsRegisterWrite[] writes = [new(0x08, 0)];
        var complete = new Ps2GsSetupState(4, 0, 0xE, true, writes);
        var incomplete = new Ps2GsSetupState(4, 0, 0xE, false, writes);
        writes[0] = new Ps2GsRegisterWrite(0x08, 5);

        Assert.Equal(0UL, complete.Clamp);
        Assert.NotEqual(complete, incomplete);
        Assert.Null(complete.Tex0);
    }

    [Fact]
    public void BuildPakSkinMaterials_ResolvedBindingRequiresAuthoredTex0EvenWhenZero()
    {
        var absent = ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(
            CreateGsSetupPacket([new(0x42, 0x44)]), 0);
        var explicitZero = ThawPs2SkinSetupMapping.ParseDirectBlockRegisters(
            CreateGsSetupPacket([new(0x42, 0x44), new(0x06, 0)]), 0);
        var observed = new List<ulong>();

        var (materials, _) = ThawPs2SkinFile.BuildPakSkinMaterials([absent, explicitZero], (tex0, _) =>
        {
            observed.Add(tex0);
            return 42;
        });

        Assert.Equal(new ulong[] { 0, 0 }, observed); // Preserve the existing resolver contract.
        Assert.Equal(2, materials.Count);
        Assert.All(materials, static material => Assert.Equal(42u, material.TextureChecksum));
        Assert.False(materials[0].HasResolvedGsTexture);
        Assert.True(materials[1].HasResolvedGsTexture);
        Assert.Null(materials[0].GsSetup!.Tex0);
        Assert.Equal(0UL, materials[1].GsSetup!.Tex0);
    }

    private static byte[] CreateGsSetupPacket(Ps2GsRegisterWrite[] writes)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0x50000000u | checked((uint)writes.Length + 1));
        writer.Write((1UL << 60) | 0x8000UL | (uint)writes.Length);
        writer.Write(0xEUL);
        foreach (var write in writes)
        {
            writer.Write(write.Value);
            writer.Write(write.Register);
        }

        return stream.ToArray();
    }

    private static ulong CreateIndexedTex0(uint cbp)
    {
        return 0x2BC0UL | (2UL << 14) | (0x14UL << 20) | (5UL << 26)
            | (5UL << 30) | ((ulong)cbp << 37) | (2UL << 51);
    }

    private static Ps2SceneNativeSource ParseCompanionSkin(ulong tex0, uint[] textureChecksums)
    {
        var data = CreatePakSkinSetupStream(0x50, [(tex0, 0x44, 7)]);
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(3u); // TEX v3.
        writer.Write((uint)textureChecksums.Length);
        writer.Write((uint)textureChecksums.Length);
        for (var group = 0; group < textureChecksums.Length; group++)
        {
            writer.Write((uint)group + 1);
            writer.Write(0u); // Group flags.
            writer.Write(1u); // One texture in each bank.
            writer.Write(textureChecksums[group]);
            writer.Write(5u); // 32 pixels wide.
            writer.Write(5u); // 32 pixels high.
            writer.Write(0x14u); // PSMT4.
            writer.Write(2u); // PSMCT16 CLUT.
            writer.Write(0u); // No mipmaps.
            while (stream.Position % 16 != 0)
            {
                writer.Write((byte)0);
            }

            writer.Write(new byte[32 + 512]); // CLUT and indexed pixels.
        }

        var source = new SkinCompanionSource(data, stream.ToArray());
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "fixture",
            SourceKind = ModelSourceKind.Ps2Scene,
            Ps2SubFormat = Ps2SceneSubFormat.PakSkin
        });
        return Assert.IsType<Ps2SceneNativeSource>(document.NativeSource);
    }

    private static byte[] CreatePakSkinSetupStream(
        int directCommand, (ulong Tex0, ulong Alpha, byte AlphaRef)[] setups)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(0UL); // Two NOPs align the first GIF packet to 16 bytes.
        foreach (var setup in setups)
        {
            writer.Write(0x11000000u); // FLUSHE.
            writer.Write(((uint)directCommand << 24) | 4u); // Four GIF quadwords.
            writer.Write((1UL << 60) | 0x8003UL); // PACKED, one register, three loops, EOP.
            writer.Write(0xEUL); // A+D descriptor.
            writer.Write(setup.Tex0);
            writer.Write(0x06UL); // TEX0_1.
            writer.Write(setup.Alpha);
            writer.Write(0x42UL); // ALPHA_1.
            writer.Write(((ulong)setup.AlphaRef << 4) | 1UL);
            writer.Write(0x47UL); // TEST_1 with alpha testing enabled.
            writer.Write(0x0300028Cu); // BASE after DIRECT, as in the original Hawk stream.
            writer.Write(0u); // NOP keeps the next GIF packet aligned.
        }

        return stream.ToArray();
    }

    private sealed class SkinCompanionSource(byte[] skin, byte[] companion) : AssetSource
    {
        public override string DisplayName => EntryName;
        public override string EntryName => "fixture.skin.ps2";
        public override byte[] ReadBytes() => skin;
        public override bool CompanionExists(string nameWithExtension) => nameWithExtension == "fixture.tex.ps2";
        public override byte[]? TryReadCompanion(string nameWithExtension) =>
            CompanionExists(nameWithExtension) ? companion : null;

        public override byte[]? TryReadCompanion(
            string stem, IReadOnlyList<string> extensions, IReadOnlyList<string>? subdirs = null) =>
            extensions.Select(extension => TryReadCompanion(stem + extension))
                .FirstOrDefault(bytes => bytes != null);
    }
}
