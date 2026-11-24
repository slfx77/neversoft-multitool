using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using static NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare.RwNeversoftMaterialFixture;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class RwBspDrawDataTests(TestPaths paths)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FullMaterialWordsRemainSeparateFromTextureWordsAndLegacyBlendBytes(bool duplicate)
    {
        byte[] textureWords = new byte[28];
        BinaryPrimitives.WriteUInt32LittleEndian(textureWords.AsSpan(24), 0x12345678);
        var texture = RwNeversoftMaterialFixture.Texture(LibraryPlugin(textureWords));
        var bytes = new byte[72];
        bytes[16] = 1; // Pass header followed by two untextured 25-byte slots.
        bytes[20] = 4;
        const ulong firstAlpha = 0xABCD123441000068;
        const ulong secondAlpha = 0xFEDCBA9876543210;
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(37), firstAlpha);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(62), secondAlpha);
        var program = LibraryPlugin(bytes);
        var material = ParseBsp(Material([.. texture,
            .. Extension(duplicate ? [.. program, .. program] : program)], textured: true));

        Assert.Equal("paint", material.TextureName);
        Assert.Equal(0x1101u, material.TextureSampler!.RawWord);
        Assert.Equal(0x12345678u, material.NeversoftTexture!.Word6);
        Assert.Equal(0x68, material.GsAlpha);
        Assert.Equal(0x34, material.GsAlphaFix);
        if (duplicate)
        {
            Assert.Null(material.NeversoftMaterial);
            return;
        }
        var actual = Assert.IsType<RwNeversoftMaterialData>(material.NeversoftMaterial);
        Assert.Equal(4, actual.PassHeader3);
        Assert.Equal(firstAlpha, actual.Slot0.GsAlpha);
        Assert.Equal(secondAlpha, actual.Slot1.GsAlpha);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SectorDrawBatchOrderIsIndependentOfTriangleCollisionFlags(bool duplicate)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            uint[] words = [1, 2, 7, 4, 5, 2, 1, 1, 0, 3, 3, 0, 2, 1];
            foreach (var word in words) writer.Write(word);
        }
        var batch = Plugin(stream.ToArray(), type: RwBinMeshParser.PluginId);
        var collision = Plugin([6, 0, 0, 0, 0xc0, 4]);
        var extension = Extension(duplicate ? [.. batch, .. collision, .. batch] : [.. batch, .. collision]);
        var observation = RwBspSectionExtensions.Read(extension, 0, extension.Length, triangleCount: 1, vertexCount: 3);
        Assert.Equal(new ushort[] { 0x04C0 }, observation.CollisionFlags);
        Assert.Null(observation.RenderInfo); // Collision-only fixture has no complete sector-render tail.
        var binMesh = observation.BinMesh;
        if (duplicate)
        {
            Assert.Null(binMesh);
            return;
        }
        Assert.NotNull(binMesh);
        Assert.Equal(1u, binMesh.Flags);
        Assert.Collection(binMesh.Meshes,
            first =>
            {
                Assert.Equal(5, first.MaterialIndex);
                Assert.Equal([2, 1, 1, 0], first.Indices);
            },
            second =>
            {
                Assert.Equal(3, second.MaterialIndex);
                Assert.Equal([0, 2, 1], second.Indices);
            });
    }

    [CorpusFact]
    public void RetailFoundryRetainsBothUvSetsItsOrderedBatchesAndCompleteMaterials()
    {
        var file = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)", "Foun.bsp");
        Assert.SkipWhen(file is null, "The retail THPS3 PS2 Foundry BSP is unavailable.");
        var world = RwBspFile.Parse(file);
        Assert.Equal(533, world.Sections.Length);
        Assert.Equal(513, world.Sections.Count(s => s.SourceBinMesh?.Flags == 1));
        Assert.Equal(20, world.Sections.Count(s => s.SourceBinMesh?.Flags == 0));
        var differentUvs = 0;
        foreach (var sector in world.Sections)
        {
            Assert.Equal(sector.Vertices.Length, sector.UVs!.Length);
            Assert.Equal(sector.Vertices.Length, sector.SecondaryUVs!.Length);
            differentUvs += sector.UVs.Zip(sector.SecondaryUVs).Count(pair => pair.First != pair.Second);
        }
        Assert.True(differentUvs > 57000);
        Assert.Equal(264, world.Materials.Length);
        Assert.All(world.Materials, material =>
        {
            var native = Assert.IsType<RwNeversoftMaterialData>(material.NeversoftMaterial);
            Assert.Equal(material.GsAlpha, unchecked((byte)native.Slot0.GsAlpha));
            Assert.Equal(material.GsAlphaFix, unchecked((byte)(native.Slot0.GsAlpha >> 32)));
            if (string.IsNullOrEmpty(material.TextureName)) return;
            Assert.NotNull(material.TextureSampler);
            Assert.NotNull(material.NeversoftTexture);
        });
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(2, 0)]
    [InlineData(8, 1)]
    [InlineData(10, 0)]
    public void LoadedIndexCountUsesOnlyTheAuthoredHideBit(byte flags, int draws)
    {
        var world = ParseBspDraw(matchingBatch: true, alias: false, missingTextureName: false, passFlags: flags);
        var geometry = RwBspDrawGeometry.Prepare(world, default);
        Assert.Equal(draws, geometry.OrderVisibleSectors([0]).Count);
        Assert.Single(world.Materials);
        var sector = Assert.Single(world.Sections);
        Assert.Single(sector.Triangles);
        Assert.Equal(new[] { 0, 1, 2 }, Assert.Single(sector.SourceBinMesh!.Meshes).Indices);
    }

    [CorpusFact]
    public void RetailFoundryRetainsSourceTrianglesAndQueuesTheLoadedDrawsInOriginalOrder()
    {
        var file = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)", "Foun.bsp");
        Assert.SkipWhen(file is null, "The retail THPS3 PS2 Foundry BSP is unavailable.");
        var world = RwBspFile.Parse(file);
        var geometry = new RenderWareBspNativeSource(world, null).PrepareDrawGeometry();
        var buckets = geometry.OrderVisibleSectors(Enumerable.Range(0, world.Sections.Length).Reverse());
        int[] hiddenMaterials = [1, 8, 23, 27, 39, 73];
        var authoredBatches = world.Sections.SelectMany(s => s.SourceBinMesh!.Meshes).Where(b => b.Indices.Count != 0).ToArray();
        Assert.Equal(1231, authoredBatches.Length);
        Assert.Equal(88, authoredBatches.Count(batch => hiddenMaterials.Contains(batch.MaterialIndex)));
        Assert.Equal(40951, world.Sections.Sum(s => s.Triangles.Length));
        Assert.Equal(1173, world.Sections.Sum(s => s.Triangles.Count(t => hiddenMaterials.Contains(t.MaterialIndex))));
        Assert.Equal(258, buckets.Count);
        Assert.Equal(Enumerable.Range(0, 264).Except(hiddenMaterials), buckets.Select(b => b.Material.MaterialIndex).Order());
        Assert.All(buckets.Take(194), bucket => Assert.False(bucket.Material.LatePhase));
        Assert.All(buckets.Skip(194), bucket => Assert.True(bucket.Material.LatePhase));
        Assert.Equal(29, buckets.Count(bucket => bucket.Material.MasksDepthWrites));
        Assert.Equal(new[] { 261, 260 }, buckets.TakeLast(2).Select(bucket => bucket.Material.MaterialIndex));
        Assert.All(buckets.TakeLast(2), bucket => Assert.Equal((ushort)2037, bucket.Material.Priority));
        Assert.Equal(1143, buckets.Sum(bucket => bucket.Batches.Count));
        var batches = buckets.SelectMany(bucket => bucket.Batches).ToArray();
        Assert.Equal(39778 * 3, batches.Sum(batch => batch.TriangleCorners.Length));
        Assert.Equal(935 * 3, buckets.Where(bucket => world.Materials[bucket.Material.MaterialIndex].TextureName is null)
            .SelectMany(bucket => bucket.Batches).Sum(batch => batch.TriangleCorners.Length));

        foreach (var bucket in buckets)
        {
            var order = bucket.Batches.Select(batch => (batch.SectorIndex, batch.BatchIndex)).ToArray();
            Assert.Equal(order.OrderByDescending(x => x.SectorIndex).ThenBy(x => x.BatchIndex), order);
        }
        // Every drawn triplet refers back to exactly one editable/collision triangle in the source sector.
        foreach (var sectorBatches in batches.GroupBy(batch => batch.SectorIndex))
        {
            var sector = world.Sections[sectorBatches.Key];
            var triangleIds = new List<int>(sector.Triangles.Length);
            var mismatched = 0;
            foreach (var batch in sectorBatches)
            {
                Assert.Same(sector, batch.Sector);
                Assert.Same(sector.SourceBinMesh!.Meshes[batch.BatchIndex], batch.Source);
                var corners = batch.TriangleCorners.Span;
                for (var i = 0; i < corners.Length; i += 3)
                {
                    var triangle = corners[i] / 3;
                    if (triangle != corners[i + 1] / 3 || triangle != corners[i + 2] / 3 ||
                        batch.Source.MaterialIndex != sector.Triangles[triangle].MaterialIndex)
                        mismatched++;
                    triangleIds.Add(triangle);
                }
            }
            Assert.Equal(0, mismatched);
            Assert.Equal(Enumerable.Range(0, sector.Triangles.Length)
                .Where(i => !hiddenMaterials.Contains(sector.Triangles[i].MaterialIndex)), triangleIds.Order());
        }
        var packed = world.Sections[0].PackedNormals![0];
        Assert.Equal((0, 1, 0, 18), ((int)packed.X, (int)packed.Y, (int)packed.Z, (int)packed.FourthLane));
    }

    private static byte[] LibraryPlugin(byte[] payload)
    {
        var chunk = Plugin(payload);
        BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(8), 0x310);
        return chunk;
    }
}
