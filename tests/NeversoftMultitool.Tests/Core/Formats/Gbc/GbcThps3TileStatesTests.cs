// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Rendering.Level2d;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3TileStatesTests(TestPaths paths)
{
    [CorpusFact]
    public void AllRetailTileStatesMatchTheOriginalDmaPixelCounts()
    {
        // Independent payload and tile census in tools/research/gbc/THPS3-TILE-DMA.md.
        int[][] counts =
        [
            [162, 172],
            [1536, 1068, 1077, 1074, 1041, 1044, 1023, 1023, 972],
            [212, 222, 215],
            [316, 296],
            [316, 330]
        ];
        (int X, int Y, int Width, int Height)[][] affectedRegions =
        [
            [(0, 124, 2, 2)],
            [(134, 30, 4, 2), (58, 77, 4, 2), (210, 77, 4, 2)],
            [(110, 57, 2, 2)],
            [(172, 125, 1, 3), (175, 125, 1, 3)],
            [(250, 126, 4, 2)]
        ];
        var token = TestContext.Current.CancellationToken;
        var levels = GbcLevel2DSource.LoadLevels(LoadRom(), token);
        for (var index = 0; index < counts.Length; index++)
        {
            var level = levels[index];
            Assert.Equal(counts[index].Length, level.TileStates.Count);
            var initial = affectedRegions[index].Select(region => ReadRegion(level, region, token)).ToArray();
            foreach (var state in level.TileStates)
            {
                var stateIndex = Assert.IsType<int>(state.TileStateIndex);
                Assert.Contains($"_tiles_{stateIndex:D2}", state.EntryName, StringComparison.Ordinal);
                Assert.Equal(level.LevelIndex, state.LevelIndex);
                Assert.Contains(state, level.MapStates);
                Assert.True(state.TryGetLayerSize(Level2DLayer.Art, out var width, out var height));
                Assert.Equal(level.Width, width);
                Assert.Equal(level.Height, height);
                var changed = affectedRegions[index].Select((region, i) =>
                    CountChangedPixels(initial[i], ReadRegion(state, region, token))).Sum();
                Assert.Equal(counts[index][stateIndex], changed);
            }
        }

        Assert.All(levels.Skip(counts.Length), level => Assert.Empty(level.TileStates));
    }

    [CorpusFact]
    public void TileStateKeepsRegionalAndFullArtConsistentAndLeavesCollisionAlone()
    {
        var token = TestContext.Current.CancellationToken;
        var levels = GbcLevel2DSource.LoadLevels(LoadRom(), token);
        var canada = levels[2];
        var tileState = canada.TileStates[1];
        var fullArt = tileState.Render(Level2DLayer.Art, token)!.Value;
        var snapshot = ReadRegion(canada, (110, 57, 2, 2), token);
        var region = ReadRegion(tileState, (110, 57, 2, 2), token);
        for (var row = 0; row < 16; row++)
        {
            var fullOffset = ((57 * 8 + row) * fullArt.Width + 110 * 8) * 4;
            Assert.True(fullArt.Rgba.AsSpan(fullOffset, 16 * 4).SequenceEqual(region.AsSpan(row * 16 * 4, 16 * 4)));
        }

        Assert.Equal(snapshot, ReadRegion(canada, (110, 57, 2, 2), token));
        var initialCollision = canada.Render(Level2DLayer.CollisionDiagnostic, token)!.Value;
        var stateCollision = tileState.Render(Level2DLayer.CollisionDiagnostic, token)!.Value;
        Assert.True(initialCollision.Rgba.AsSpan().SequenceEqual(stateCollision.Rgba));
    }

    private byte[] LoadRom()
    {
        var path = paths.FindGbcRom("Tony Hawk's Pro Skater 3 (2001-11, GBC - Final)");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static byte[] ReadRegion(GbcLevel2DSource level, (int X, int Y, int Width, int Height) region,
        CancellationToken token)
    {
        var pixels = new byte[region.Width * region.Height * 64 * 4];
        level.RenderRegion(Level2DLayer.Art, region.X * 8, region.Y * 8, region.Width * 8, region.Height * 8,
            pixels, token);
        return pixels;
    }

    private static int CountChangedPixels(ReadOnlySpan<byte> initial, ReadOnlySpan<byte> state)
    {
        var changed = 0;
        for (var i = 0; i < initial.Length; i += 4)
        {
            if (!initial.Slice(i, 4).SequenceEqual(state.Slice(i, 4)))
            {
                changed++;
            }
        }

        return changed;
    }
}
