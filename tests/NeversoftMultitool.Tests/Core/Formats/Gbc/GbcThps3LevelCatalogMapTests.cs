using NeversoftMultitool.Core.Formats.Gbc;
using System.Text.Json;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed partial class GbcThps3LevelCatalogTests
{
    [Fact]
    public void TwentyAuthoredCopiesAndCompleteGeneratedSequenceMatchIndependentMapAndRasterHashes()
    {
        var token = TestContext.Current.CancellationToken;
        var rom = LoadRom();
        var levels = GbcThps3LevelCatalog.Load(rom, token);
        var copies = GbcThps3MapCopyCatalog.Load(rom, token);
        using var golden = JsonDocument.Parse(File.ReadAllBytes(
            Path.Combine(paths.GoldenFilesDir!, "GbcThps3MapCopy.json")));
        var count = 0;
        foreach (var expected in golden.RootElement.GetProperty("resultingAuthoredRasters").EnumerateArray())
        {
            var levelIndex = expected.GetProperty("level").GetInt32();
            var state = copies.CreateInitialWram(levelIndex, token);
            var descriptor = expected.GetProperty("descriptorIndex");
            if (descriptor.ValueKind == JsonValueKind.Null)
            {
                foreach (var generated in copies.GeneratedDescriptors)
                {
                    Convert.FromHexString(generated.RawHex).CopyTo(state, 0x9D2);
                    state = copies.ApplyGeneratedDescriptor(generated.Ordinal, state, token: token).ReadWram();
                }
            }
            else state = copies.ApplyDescriptor(descriptor.GetInt32(), state, token: token).ReadWram();
            var level = levels.Levels[levelIndex];
            var visual = GbcThps3MapCopyCatalog.ReadVisualMap(state, level.WidthMetatiles, level.HeightMetatiles);
            var collision = GbcThps3MapCopyCatalog.ReadCollisionMap(state, level.WidthMetatiles, level.HeightMetatiles);
            Assert.Equal(expected.GetProperty("visualMapU16LeSha256").GetString(), Hash(LittleEndian(visual)));
            Assert.Equal(expected.GetProperty("collisionMapSha256").GetString(), Hash(collision));
            using var background = GbcRasterOracle.Image(levels.RenderBackgroundFromMap(levelIndex, visual, token));
            using var diagnostic = GbcRasterOracle.Image(levels.RenderCollisionDiagnosticFromMap(levelIndex, collision, token));
            Assert.Equal(expected.GetProperty("backgroundRgbaSha256").GetString(), Hash(Pixels(background)));
            Assert.Equal(expected.GetProperty("collisionDiagnosticRgbaSha256").GetString(), Hash(Pixels(diagnostic)));
            count++;
        }
        Assert.Equal(21, count);
    }

    [Fact]
    public void ExplicitInitialMapsRetainEveryAuthoredBackgroundAndDiagnosticPixel()
    {
        var catalog = GbcThps3LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        using var golden = LoadGolden();
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Index];
            var visual = catalog.ReadVisualMap(level.Index);
            var collision = catalog.ReadCollisionMap(level.Index);
            var visualBefore = (ushort[])visual.Clone();
            var collisionBefore = (byte[])collision.Clone();
            using var background = GbcRasterOracle.Image(catalog.RenderBackgroundFromMap(level.Index, visual, TestContext.Current.CancellationToken));
            using var diagnostic = GbcRasterOracle.Image(catalog.RenderCollisionDiagnosticFromMap(level.Index, collision, TestContext.Current.CancellationToken));
            Assert.Equal(expected.GetProperty("backgroundRgbaSha256").GetString(), Hash(Pixels(background)));
            Assert.Equal(expected.GetProperty("diagnosticRgbaSha256").GetString(), Hash(Pixels(diagnostic)));
            Assert.Equal(visualBefore, visual);
            Assert.Equal(collisionBefore, collision);
            Assert.Equal(visualBefore, catalog.ReadVisualMap(level.Index));
            Assert.Equal(collisionBefore, catalog.ReadCollisionMap(level.Index));
        }
    }

    [Fact]
    public void ExplicitMapsRejectForeignDictionaryRecordsWrongExtentsAndCancellation()
    {
        var catalog = GbcThps3LevelCatalog.Load(LoadRom(), TestContext.Current.CancellationToken);
        var visual = catalog.ReadVisualMap(1);
        var collision = catalog.ReadCollisionMap(1);
        var originalVisual = (ushort[])visual.Clone();
        var originalCollision = (byte[])collision.Clone();
        Assert.Throws<ArgumentException>(() => catalog.RenderBackgroundFromMap(1, visual.AsSpan(1)));
        Assert.Throws<ArgumentException>(() => catalog.RenderCollisionDiagnosticFromMap(1, collision.AsSpan(1)));
        Assert.Throws<ArgumentException>(() => catalog.RenderBackgroundFromMap(1, new ushort[visual.Length + 1]));
        Assert.Throws<ArgumentException>(() => catalog.RenderCollisionDiagnosticFromMap(1, new byte[collision.Length + 1]));
        visual[^1] = checked((ushort)catalog.Levels[1].VisualDictionary.ReferencedPrefixRecords);
        collision[^1] = checked((byte)catalog.Levels[1].CollisionDictionary.ReferencedPrefixRecords);
        Assert.Throws<InvalidDataException>(() => catalog.RenderBackgroundFromMap(1, visual));
        Assert.Throws<InvalidDataException>(() => catalog.RenderCollisionDiagnosticFromMap(1, collision));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderBackgroundFromMap(9, originalVisual));
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.RenderCollisionDiagnosticFromMap(-1, originalCollision));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => catalog.RenderBackgroundFromMap(1, originalVisual, cancellation.Token));
        Assert.Throws<OperationCanceledException>(() => catalog.RenderCollisionDiagnosticFromMap(1, originalCollision, cancellation.Token));
        Assert.Equal(originalVisual, catalog.ReadVisualMap(1));
        Assert.Equal(originalCollision, catalog.ReadCollisionMap(1));
    }
}
