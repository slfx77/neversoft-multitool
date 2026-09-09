using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3CollisionTests(TestPaths paths)
{
    [Fact]
    public void AllControlledClassifiersMatchNativeRegistersAndStickyFlagsWithoutRomFixture()
    {
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("controlled").EnumerateArray())
        {
            if (sample.GetProperty("kind").GetString() == "mask")
            {
                continue;
            }

            var raw = sample.GetProperty("rawReturn");
            var inputFlags = Flags(sample.GetProperty("inputFlags"));
            var preserved = inputFlags;
            var actual = GbcThps3Collision.Classify((ushort)I(raw, "HL"), (byte)I(sample, "activePlane"), inputFlags);
            var expected = sample.GetProperty("classified");
            Assert.Equal(I(expected, "A"), actual.A);
            Assert.Equal(I(expected, "F"), actual.F);
            Assert.Equal(I(expected, "HL"), actual.HL);
            Assert.Equal(I(expected, "PC"), actual.NativeReturnAddress);
            Assert.Equal(Flags(sample.GetProperty("classifiedFlags")), actual.Flags);
            Assert.Equal(preserved, inputFlags);
            count++;
        }

        Assert.Equal(29, count);
    }

    [Fact]
    public void EverySpanFamilyAndEndpointMatchesNativeAnchorsWithoutRomFixture()
    {
        using var golden = Golden();
        var count = 0;
        var families = new HashSet<(byte, byte)>();
        var flags = new HashSet<byte>();
        foreach (var sample in golden.RootElement.GetProperty("controlled").EnumerateArray())
        {
            if (sample.GetProperty("kind").GetString() != "span")
            {
                continue;
            }

            var input = sample.GetProperty("anchorEntry");
            var expected = sample.GetProperty("returned");
            var actual =
                GbcThps3Collision.ReconstructAnchor((byte)I(input, "A"), (ushort)I(input, "BC"),
                    (ushort)I(input, "DE"));
            Assert.Equal(I(expected, "A"), actual.A);
            Assert.Equal(I(expected, "F"), actual.F);
            Assert.Equal(I(expected, "BC"), actual.BC);
            Assert.Equal(I(expected, "DE"), actual.DE);
            Assert.Equal(I(expected, "HL"), actual.HL);
            Assert.Equal(sample.GetProperty("nativeAnchorBytesHex").GetString(), actual.NativeAnchorBytesHex);
            var bytes = Convert.FromHexString(actual.NativeAnchorBytesHex);
            Assert.Equal(bytes[0], actual.Class);
            Assert.Equal(bytes[1], actual.Span);
            Assert.Equal(bytes[2], actual.Orientation);
            families.Add((actual.Span, actual.Orientation));
            flags.Add(actual.F);
            count++;
        }

        Assert.Equal(12, count);
        Assert.Equal(6, families.Count);
        Assert.Equal(new byte[] { 0, 128 }, flags.Order().ToArray());
    }

    [Fact]
    public void AllControlledAndNaturalRawQueriesMatchRomAndNativeProvenance()
    {
        var rom = Rom();
        var collision = new GbcThps3Collision(GbcThps3LevelCatalog.Load(rom, token: TestContext.Current.CancellationToken));
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("controlled").EnumerateArray())
        {
            var input = sample.GetProperty("input");
            var actual = collision.Query(I(sample, "level"), (ushort)I(input, "BC"), (ushort)I(input, "DE"), (ushort)I(sample, "heightReductionD812"), TestContext.Current.CancellationToken);
            var expected = sample.GetProperty("sourceCell");
            Assert.Equal(I(sample, "maximumX"), actual.MaximumLookupX);
            Assert.Equal(I(sample, "maximumY"), actual.MaximumLookupY);
            Assert.Equal(I(input, "BC"), actual.BC);
            Assert.Equal(I(input, "DE"), actual.DE);
            Assert.Equal(actual.BC, actual.LookupX);
            Assert.Equal(actual.DE, actual.LookupY);
            Assert.Equal(I(expected, "cellIndex"), actual.CellIndex);
            Assert.Equal(I(expected, "metatileIndex"), actual.MetatileIndex);
            Assert.Equal(I(expected, "quadrant"), actual.Quadrant);
            Assert.Equal(I(expected, "shape"), actual.Shape);
            Assert.Equal(I(expected, "plane"), actual.Plane);
            Assert.Equal(I(expected, "sourceBank"), actual.DictionaryWordSource.Bank);
            Assert.Equal(I(expected, "sourceAddress"), actual.DictionaryWordSource.Address);
            Assert.Equal(I(expected, "sourceOffset"), actual.DictionaryWordSource.RomOffset);
            Assert.Equal(I(expected, "mapDescriptorOffset"), actual.MapSource.DescriptorOffset);
            Assert.Equal(I(expected, "mapDecodedOffset"), actual.MapDecodedOffset);
            Assert.Equal(6 + actual.CellIndex / 4096, actual.WramBank);
            Assert.Equal(0xd000 + actual.MapDecodedOffset, actual.WramAddress);
            var rawWord = rom.AsSpan(actual.DictionaryWordSource.RomOffset, 2);
            Assert.Equal(expected.GetProperty("sourceWordHex").GetString(), Convert.ToHexStringLower(rawWord));
            Assert.Equal(Hash(rawWord), actual.DictionaryWordSource.Sha256);
            Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(rawWord), actual.HL);
            if (sample.TryGetProperty("rawReturn", out var native))
            {
                Assert.Equal(I(native, "HL"), actual.HL);
            }

            count++;
        }

        foreach (var sample in golden.RootElement.GetProperty("naturalQueries").EnumerateArray())
        {
            var actual = collision.Query(I(sample, "level"), (ushort)I(sample, "inputX"), (ushort)I(sample, "inputY"), (ushort)I(sample, "heightReductionD812"), TestContext.Current.CancellationToken);
            var expected = sample.GetProperty("returned");
            Assert.Equal(I(expected, "BC"), actual.BC);
            Assert.Equal(I(expected, "DE"), actual.DE);
            Assert.Equal(I(expected, "HL"), actual.HL);
            count++;
        }

        Assert.Equal(46, count);
    }

    [Fact]
    public void NaturalHitRowsAndControlledEmptyColumnMatchEveryNativeReturnRegister()
    {
        var rom = Rom();
        var collision = new GbcThps3Collision(GbcThps3LevelCatalog.Load(rom, token: TestContext.Current.CancellationToken));
        using var golden = Golden();
        var hitRows = new HashSet<int>();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("naturalColumns").EnumerateArray())
        {
            var actual = collision.TestColumn((byte)I(sample, "shape"), (ushort)I(sample, "inputX"), (ushort)I(sample, "inputY"), TestContext.Current.CancellationToken);
            AssertColumn(sample.GetProperty("returned"), actual);
            Assert.True(actual.Hit);
            Assert.Equal(Hash(rom.AsSpan(actual.MaskSource.RomOffset, 16)), actual.MaskSource.Sha256);
            hitRows.Add(actual.Row);
            count++;
        }

        foreach (var sample in golden.RootElement.GetProperty("controlled").EnumerateArray())
        {
            if (sample.GetProperty("kind").GetString() != "mask")
            {
                continue;
            }

            var input = sample.GetProperty("input");
            var actual = collision.TestColumn((byte)I(input, "A"), (ushort)I(input, "BC"), (ushort)I(input, "DE"), TestContext.Current.CancellationToken);
            AssertColumn(sample.GetProperty("returned"), actual);
            Assert.False(actual.Hit);
            Assert.Equal(8, actual.Row);
            Assert.Equal(16, actual.MaskSource.Bytes);
            count++;
        }

        Assert.Equal(17, count);
        Assert.Equal(Enumerable.Range(0, 8), hitRows.Order());
    }

    [Fact]
    public void BoundedCompositionOfContractsMatchesFiveRetainedNaturalVerticalReturns()
    {
        var collision = new GbcThps3Collision(GbcThps3LevelCatalog.Load(Rom(), token: TestContext.Current.CancellationToken));
        using var golden = Golden();
        var count = 0;
        foreach (var sample in golden.RootElement.GetProperty("naturalVertical").EnumerateArray())
        {
            // Test-only source caller composition. No general movement API is
            // introduced: these retained calls exercise only classes0/1/2.
            var x = unchecked((ushort)(I(sample, "worldX") - 64));
            var y = unchecked((ushort)((I(sample, "worldY") - 64) & 0xfff8));
            var flags = default(GbcThps3Collision.SearchFlags);
            var steps = 0;

            byte Query()
            {
                Assert.True(++steps <= 64, "Retained native example exceeded its bounded query composition");
                var cell = collision.Query(I(sample, "level"), x, y, (ushort)I(sample, "heightReductionD812"));
                var classified = GbcThps3Collision.Classify(cell.HL, (byte)I(sample, "activePlane"), flags);
                flags = classified.Flags;
                return classified.A;
            }

            var value = Query();
            flags = flags with { D7CE = flags.D7CD };
            if (value == 1)
            {
                while (value == 1)
                {
                    y = unchecked((ushort)(y - 8));
                    value = Query();
                }

                if (value == 0)
                {
                    y = unchecked((ushort)(y + 8));
                    value = 1;
                }
            }
            else if (value == 0)
            {
                while (value == 0)
                {
                    y = unchecked((ushort)(y + 8));
                    value = Query();
                }
            }

            Assert.InRange(value, (byte)1, (byte)2);
            if (value == 2)
            {
                var column = collision.TestColumn(value, x, y, TestContext.Current.CancellationToken);
                Assert.True(column.Hit);
                y = column.DE;
            }

            var restored = unchecked((ushort)(y + 64));
            var expected = sample.GetProperty("returned");
            Assert.Equal(I(expected, "A"), value);
            Assert.Equal(I(expected, "BC"), x);
            Assert.Equal(I(expected, "DE"), restored);
            Assert.Equal(I(expected, "HL"), restored);
            Assert.Equal(Flags(sample.GetProperty("returnedFlags")), flags);
            count++;
        }

        Assert.Equal(5, count);
    }

    [Fact]
    public void InvalidClassesAndAnchorsCannotMutateCallerFlags()
    {
        var flags = new GbcThps3Collision.SearchFlags(65, 82, 99, 116);
        var before = flags;
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps3Collision.Classify(62, 0, flags));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps3Collision.Classify(0x0401, 0, flags));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps3Collision.ReconstructAnchor(15, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => GbcThps3Collision.ReconstructAnchor(54, 0, 0));
        Assert.Equal(before, flags);
    }

    [Fact]
    public void LookupClampingKeepsCallerCoordinatesAndRejectsUnbackedCapsAndCancellation()
    {
        var catalog = GbcThps3LevelCatalog.Load(Rom(), TestContext.Current.CancellationToken);
        var collision = new GbcThps3Collision(catalog);
        var high = collision.Query(1, 65535, 32768, 32, TestContext.Current.CancellationToken);
        Assert.Equal((ushort)65535, high.BC);
        Assert.Equal((ushort)32768, high.DE);
        Assert.Equal((ushort)0, high.LookupX);
        Assert.Equal((ushort)0, high.LookupY);
        var capped = collision.Query(1, 32767, 32767, 32, TestContext.Current.CancellationToken);
        Assert.Equal((ushort)2175, capped.LookupX);
        Assert.Equal((ushort)767, capped.LookupY);
        Assert.Equal((ushort)32767, capped.BC);
        Assert.Equal((ushort)32767, capped.DE);
        var full = collision.Query(1, 0, 32767, 0, TestContext.Current.CancellationToken);
        Assert.Equal((ushort)799, full.LookupY);
        var before = collision.Query(1, 2064, 664, 32, TestContext.Current.CancellationToken);
        Assert.Throws<ArgumentOutOfRangeException>(() => collision.Query(9, 0, 0, 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => collision.Query(-1, 0, 0, 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => collision.Query(1, 0, 0, 800, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => collision.TestColumn(62, 0, 0, TestContext.Current.CancellationToken));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => collision.Query(1, 0, 0, 0, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => collision.TestColumn(0, 0, 0, cancelled.Token));
        Assert.Throws<OperationCanceledException>(() => new GbcThps3Collision(catalog, cancelled.Token));
        Assert.Equal(before, collision.Query(1, 2064, 664, 32, token: TestContext.Current.CancellationToken));
    }

    private static void AssertColumn(JsonElement expected, GbcThps3Collision.ColumnResult actual)
    {
        Assert.Equal(I(expected, "A"), actual.A);
        Assert.Equal(I(expected, "B"), actual.B);
        Assert.Equal(I(expected, "C"), actual.C);
        Assert.Equal(I(expected, "DE"), actual.DE);
        Assert.Equal(I(expected, "HL"), actual.HL);
        Assert.Equal(I(expected, "F"), actual.F);
    }

    private JsonDocument Golden()
    {
        return JsonDocument.Parse(
            File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3CollisionNative.json")));
    }

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path == null, "THPS3 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private static GbcThps3Collision.SearchFlags Flags(JsonElement value)
    {
        return new GbcThps3Collision.SearchFlags((byte)I(value, "D7CC"), (byte)I(value, "D7CD"), (byte)I(value, "D7CE"),
            (byte)I(value, "D7D1"));
    }

    private static int I(JsonElement value, string name)
    {
        return value.GetProperty(name).GetInt32();
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}