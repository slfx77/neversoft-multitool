using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.Geom;

public sealed class Thps4Ps2CollisionPackageTests(TestPaths paths)
{
    private const string Entry = "Levels/Alc/Alc.col.ps2";
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(4114)]
    public void Read_LiteralGroupsConsumeExactBytesAndReturnAnIndependentBuffer(int length)
    {
        var expected = Enumerable.Range(0, length).Select(static value => (byte)(value % 251)).ToArray();
        var package = Package(Literals(expected), expected.Length);
        var original = package.ToArray();

        var actual = Thps4Ps2CollisionPackage.Read(package, Entry, TestContext.Current.CancellationToken);

        Assert.Equal(expected, actual);
        Assert.Equal(original, package);
        actual[0] ^= 0xFF;
        Assert.Equal(original, package);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(18)]
    public void Read_BackReferenceUsesOnlyTheSourceInitializedSpacePrefix(int count)
    {
        byte[] compressed = [0, 0, (byte)(count - 3)];

        var actual = Thps4Ps2CollisionPackage.Read(Package(compressed, count), Entry, TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Repeat((byte)0x20, count), actual);
    }

    [Fact]
    public void Read_OverlappingReferenceObservesBytesWrittenEarlierInTheSameToken()
    {
        // Literal A goes to ring 4078; the following 18-byte match starts there.
        // Copying the source in one bulk operation would not reproduce this run.
        byte[] compressed = [0x01, (byte)'A', 0xEE, 0xFF];

        var actual = Thps4Ps2CollisionPackage.Read(Package(compressed, 19), Entry, TestContext.Current.CancellationToken);

        Assert.Equal(Enumerable.Repeat((byte)'A', 19), actual);
    }

    [Fact]
    public void Read_InitializedPrefixCanExtendIntoTheTailThroughOverlappingWrites()
    {
        // At 4077, the first space writes 4078 before the second read reaches it.
        byte[] compressed = [0, 0xED, 0xF1];

        var actual = Thps4Ps2CollisionPackage.Read(Package(compressed, 4), Entry, TestContext.Current.CancellationToken);

        Assert.Equal("    "u8.ToArray(), actual);
    }

    [Fact]
    public void Read_ReferenceAndDestinationWrapAroundTheRingIndependently()
    {
        var prefix = "abcdefghijklmnopqr"u8.ToArray();
        // The last literal flag group has two used bits; its third token is a
        // six-byte match at 4094. It reads q,r,then the newly written q,r pairs.
        byte[] compressed = [.. Literals(prefix), 0xFE, 0xF3];

        var actual = Thps4Ps2CollisionPackage.Read(Package(compressed, 24), Entry, TestContext.Current.CancellationToken);

        Assert.Equal("abcdefghijklmnopqrqrqrqr"u8.ToArray(), actual);
    }

    [Fact]
    public void Read_AFullRingRevolutionRetainsTheCorrectAbsoluteReferenceIndices()
    {
        var prefix = Enumerable.Range(0, 4096).Select(static value => (byte)(value % 251)).ToArray();
        // Exactly 512 full literal groups, then a new group referencing ring 4078.
        byte[] compressed = [.. Literals(prefix), 0, 0xEE, 0xFF];

        var actual = Thps4Ps2CollisionPackage.Read(Package(compressed, 4114), Entry, TestContext.Current.CancellationToken);

        Assert.Equal(prefix.Concat(prefix.Take(18)), actual);
    }

    [Theory]
    [InlineData("Levels/Alc/Alc.col.ps2", "levels\\ALC\\alc.COL.PS2")]
    [InlineData("LEVELS\\alc/ALC.COL.ps2", "Levels/Alc/Alc.col.ps2")]
    [InlineData("Levels/sk4ed2_shell/sk4ed2_shell.col.ps2", "levels\\SK4ED2_SHELL\\sk4ed2_shell.col.ps2")]
    public void Read_LiteralOwnerComparisonNormalizesOnlyAsciiCaseAndSlashes(string stored, string expected)
    {
        var actual = Thps4Ps2CollisionPackage.Read(Package([1, 42], 1, stored), expected, TestContext.Current.CancellationToken);

        Assert.Equal(new byte[] { 42 }, actual);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/Levels/Alc/Alc.col.ps2")]
    [InlineData("C:/Levels/Alc/Alc.col.ps2")]
    [InlineData("Levels//Alc/Alc.col.ps2")]
    [InlineData("Levels/../Alc.col.ps2")]
    [InlineData("Levels/Alc/../Alc.col.ps2")]
    [InlineData("Levels/Alc/Alc.col.ps2/")]
    [InlineData("Levels/Alc/Alc.col.ps2:stream")]
    [InlineData("Levels/Alc/Alc.col.ps2 ")]
    [InlineData("Levels/Alc/Alc.col.ps2.")]
    [InlineData("Levels/Alc/Other.col.ps2")]
    [InlineData("Levels/Alc./Alc..col.ps2")]
    [InlineData("Levels/%41lc/%41lc.col.ps2")]
    [InlineData("Levels/Ålc/Ålc.col.ps2")]
    [InlineData("Levels/Alc/Alc.col.ps2\0ignored")]
    public void Read_UnsafeOrNonLiteralExpectedAndStoredPathsReject(string invalid)
    {
        var validPackage = Package([1, 42], 1);
        Assert.Throws<InvalidDataException>(() => Thps4Ps2CollisionPackage.Read(validPackage, invalid, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() =>
            Thps4Ps2CollisionPackage.Read(Package([1, 42], 1, invalid), Entry, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Read_DifferentValidOwnerRejectsRatherThanSelectingItsOnlyEntry()
    {
        Assert.Throws<InvalidDataException>(() =>
            Thps4Ps2CollisionPackage.Read(Package([1, 42], 1), "Levels/hof/hof.col.ps2", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("truncated-header")]
    [InlineData("total-too-small")]
    [InlineData("total-too-large")]
    [InlineData("v3")]
    [InlineData("v4")]
    [InlineData("no-entry")]
    [InlineData("multiple-entries")]
    [InlineData("negative-entry-count")]
    [InlineData("zero-expanded")]
    [InlineData("negative-expanded")]
    [InlineData("impossible-expansion")]
    [InlineData("token-count-mismatch")]
    [InlineData("uncompressed")]
    [InlineData("negative-compressed")]
    [InlineData("overflowing-compressed")]
    [InlineData("zero-name")]
    [InlineData("negative-name")]
    [InlineData("unaligned-name")]
    [InlineData("oversized-name")]
    [InlineData("reserved")]
    [InlineData("unterminated-name")]
    [InlineData("non-ascii-name")]
    [InlineData("nonzero-name-padding")]
    [InlineData("nonzero-data-padding")]
    [InlineData("truncated-data-padding")]
    [InlineData("extra-container-bytes")]
    public void Read_MalformedFramingRejectsBeforeReturningPayload(string mutation)
    {
        var package = Package([3, 1, 2], 2);
        switch (mutation)
        {
            case "truncated-header": package = package[..23]; break;
            case "total-too-small": Put32(package, 0, package.Length - 1); break;
            case "total-too-large": Put32(package, 0, package.Length + 1); break;
            case "v3": Put32(package, 4, unchecked((int)0xABCD0003)); break;
            case "v4": Put32(package, 4, unchecked((int)0xABCD0004)); break;
            case "no-entry": Put32(package, 8, 0); break;
            case "multiple-entries": Put32(package, 8, 2); break;
            case "negative-entry-count": Put32(package, 8, -1); break;
            case "zero-expanded": Put32(package, 12, 0); break;
            case "negative-expanded": Put32(package, 12, -1); break;
            case "impossible-expansion": Put32(package, 12, 1_000_000_000); break;
            case "token-count-mismatch": Put32(package, 12, 27); break;
            case "uncompressed": Put32(package, 16, 0); break;
            case "negative-compressed": Put32(package, 16, -1); break;
            case "overflowing-compressed": Put32(package, 16, int.MaxValue); break;
            case "zero-name": Put16(package, 20, 0); break;
            case "negative-name": Put16(package, 20, -1); break;
            case "unaligned-name": Put16(package, 20, 23); break;
            case "oversized-name": Put16(package, 20, 32764); break;
            case "reserved": Put16(package, 22, 1); break;
            case "unterminated-name": package.AsSpan(24, 24).Fill((byte)'A'); break;
            case "non-ascii-name": package[31] = 0xC1; break;
            case "nonzero-name-padding": package[47] = 1; break;
            case "nonzero-data-padding": package[^1] = 1; break;
            case "truncated-data-padding":
                package = package[..^1];
                Put32(package, 0, package.Length);
                break;
            case "extra-container-bytes":
                package = [.. package, 0, 0, 0, 0];
                Put32(package, 0, package.Length);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(mutation));
        }

        Assert.Throws<InvalidDataException>(() => Thps4Ps2CollisionPackage.Read(package, Entry, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("01", 1)] // Flag with no literal.
    [InlineData("0000", 3)] // Truncated two-byte back-reference.
    [InlineData("FF0102030405060708", 9)] // Missing next flag group.
    [InlineData("000000", 2)] // Complete token cannot be clipped to declared size.
    [InlineData("03010200", 2)] // Trailing compressed byte, even when zero.
    [InlineData("FF01", 1)] // Unused flag bits are not zero.
    [InlineData("800000", 3)] // Unused flag bit after a complete match.
    [InlineData("00EEF0", 3)] // Initial tail is not source-initialized to zero.
    [InlineData("00FFF0", 3)] // Nor can a reference wrap from unwritten 4095.
    public void Read_IncompleteOverlongOrStateDependentTokenStreamsReject(string hex, int expandedSize)
    {
        var package = Package(Convert.FromHexString(hex), expandedSize);

        Assert.Throws<InvalidDataException>(() => Thps4Ps2CollisionPackage.Read(package, Entry, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Read_AlreadyCancelledWinsBeforeValidationOrAllocation(bool malformed)
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var package = malformed ? [] : Package([1, 42], 1);

        var error = Assert.Throws<OperationCanceledException>(() =>
            Thps4Ps2CollisionPackage.Read(package, Entry, cancellation.Token));

        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    [Fact]
    public void Read_SmallShippingEditorShellMatchesIndependentlyDecodedPayloadHash()
    {
        var packagePath = paths.SampleBuildsDir == null
            ? null
            : Path.Combine(
                paths.SampleBuildsDir, Build, "SKATE4", "pre", "sk4ed2_shellcol.pre");
        Assert.SkipWhen(packagePath == null || !File.Exists(packagePath),
            "The exact THPS4 PS2 small collision PRE witness is unavailable");
        var package = File.ReadAllBytes(packagePath);
        Assert.Equal(14_944, package.Length);
        Assert.Equal("6477704393a8b761c757d62046e2ca5a434a722434ab50e541ce9d72e11bc2f6",
            Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant());

        var payload = Thps4Ps2CollisionPackage.Read(package,
            "Levels/sk4ed2_shell/sk4ed2_shell.col.ps2", TestContext.Current.CancellationToken);

        Assert.Equal(37_174, payload.Length);
        Assert.Equal(8u, BinaryPrimitives.ReadUInt32LittleEndian(payload));
        Assert.Equal("0e731df496dcf8fdcf60e3b1170bc2dbe92b82318dc3581a58b030b944cc9fb3",
            Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant());
    }

    private static byte[] Package(byte[] compressed, int expandedSize, string name = Entry)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var nameSize = (nameBytes.Length + 4) & ~3;
        var package = new byte[24 + nameSize + ((compressed.Length + 3) & ~3)];
        Put32(package, 0, package.Length);
        Put32(package, 4, unchecked((int)0xABCD0002));
        Put32(package, 8, 1);
        Put32(package, 12, expandedSize);
        Put32(package, 16, compressed.Length);
        Put16(package, 20, checked((short)nameSize));
        nameBytes.CopyTo(package, 24);
        compressed.CopyTo(package, 24 + nameSize);
        return package;
    }

    private static byte[] Literals(byte[] bytes)
    {
        var compressed = new List<byte>();
        for (var offset = 0; offset < bytes.Length; offset += 8)
        {
            var length = Math.Min(8, bytes.Length - offset);
            compressed.Add((byte)((1 << length) - 1));
            for (var index = 0; index < length; index++)
            {
                compressed.Add(bytes[offset + index]);
            }
        }

        return compressed.ToArray();
    }

    private static void Put32(byte[] bytes, int offset, int value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(offset), value);
    }

    private static void Put16(byte[] bytes, int offset, short value)
    {
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(offset), value);
    }
}