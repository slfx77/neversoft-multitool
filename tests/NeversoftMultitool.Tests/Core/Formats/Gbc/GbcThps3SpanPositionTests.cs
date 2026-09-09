using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps3SpanPositionTests(TestPaths paths)
{
    [Fact]
    public void EveryTableByteAndAllOriginalBoundaryCasesMatch()
    {
        var rom = Rom();
        var math = GbcThps3SpanPosition.Load(rom, TestContext.Current.CancellationToken);
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "GbcThps3SpanPosition.json")));
        var rows = golden.RootElement.GetProperty("cases");
        Assert.Equal(17744, rows.GetArrayLength());
        var offsets = new HashSet<int>();
        foreach (var row in rows.EnumerateArray())
        {
            var input = row[1];
            var result = math.Evaluate(U(input[0]), U(input[1]), U(input[2]), U(input[3]), (byte)input[4].GetInt32(), (byte)input[5].GetInt32(), TestContext.Current.CancellationToken);
            Assert.Equal(U(row[2]), result.MagnitudeX);
            Assert.Equal(U(row[3]), result.MagnitudeY);
            Assert.Equal(row[4].GetBoolean(), result.NegativeX);
            Assert.Equal(U(row[7]), result.RawAngle);
            Assert.Equal(U(row[8]), result.OrientedAngle);
            Assert.Equal(U(row[9]), result.PositionD7C0);
            if (row[5].ValueKind == JsonValueKind.Null)
            {
                Assert.Null(result.LookupSource);
                Assert.Null(result.TableValue);
            }
            else
            {
                var source = Assert.IsType<GbcThps3SpanPosition.Source>(result.LookupSource);
                Assert.Equal(U(row[5]), source.Address);
                Assert.Equal((byte)row[6].GetInt32(), result.TableValue);
                Assert.Equal(4, source.Bank);
                Assert.Equal(1, source.Bytes);
                Assert.Equal(0x10000 + source.Address - 0x4000, source.RomOffset);
                Assert.Equal(Hash(rom.AsSpan(source.RomOffset, 1)), source.Sha256);
                offsets.Add(source.RomOffset);
            }
        }

        Assert.Equal(16384, offsets.Count);
        foreach (var (source, bytes) in new[]
                 {
                     (math.MathSource, math.ReadMathSource()),
                     (math.ConsumerSource, math.ReadConsumerSource()), (math.TableSource, math.ReadTable())
                 })
        {
            var expected = golden.RootElement.GetProperty("sources").EnumerateArray()
                .Single(x => x.GetProperty("role").GetString() == source.Role);
            Assert.Equal(expected.GetProperty("romOffset").GetInt32(), source.RomOffset);
            Assert.Equal(expected.GetProperty("bytes").GetInt32(), source.Bytes);
            Assert.Equal(expected.GetProperty("sha256").GetString(), source.Sha256);
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), bytes);
        }
    }

    [Fact]
    public void RestoredAnchorsSourceIsolationAndRejectedInputsPreserveExactResults()
    {
        var rom = Rom();
        var math = GbcThps3SpanPosition.Load(rom, TestContext.Current.CancellationToken);
        for (byte shape = 0x10; shape <= 0x35; shape++)
        {
            var anchor = GbcThps3Collision.ReconstructAnchor(shape, 65535, 0);
            Assert.Equal(math.Evaluate(1, 9, anchor.BC, anchor.DE, anchor.Span, anchor.Orientation, token: TestContext.Current.CancellationToken),
                math.Evaluate(anchor, 1, 9, token: TestContext.Current.CancellationToken));
            Assert.Throws<ArgumentException>(() => math.Evaluate(anchor with { BC = (ushort)(anchor.BC ^ 1) }, 1, 9, TestContext.Current.CancellationToken));
        }

        var before = math.Evaluate(1088, 1085, 1024, 1024, 72, 0, TestContext.Current.CancellationToken);
        rom[0x10000] ^= 255;
        Array.Fill(math.ReadTable(), (byte)0);
        Array.Fill(math.ReadMathSource(), (byte)0);
        Array.Fill(math.ReadConsumerSource(), (byte)0);
        Assert.Equal(before, math.Evaluate(1088, 1085, 1024, 1024, 72, 0, token: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps3SpanPosition.Load(rom, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => GbcThps3SpanPosition.Load(new byte[1], TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => GbcThps3SpanPosition.Load(rom, new CancellationToken(true)));
        Assert.Throws<OperationCanceledException>(() => math.Evaluate(0, 0, 0, 0, 72, 0, new CancellationToken(true)));
        Assert.Throws<ArgumentOutOfRangeException>(() => math.Evaluate(0, 0, 0, 0, 0, 0, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => math.Evaluate(0, 0, 0, 0, 72, 2, TestContext.Current.CancellationToken));
        Assert.Equal(before, math.Evaluate(1088, 1085, 1024, 1024, 72, 0, token: TestContext.Current.CancellationToken));
    }

    private byte[] Rom()
    {
        var file = paths.FindSampleFile("Tony Hawk's Pro Skater 3 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(file is null, "THPS3 GBC cartridge is unavailable");
        return File.ReadAllBytes(file);
    }

    private static ushort U(JsonElement value)
    {
        return value.GetUInt16();
    }

    private static string Hash(ReadOnlySpan<byte> bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}