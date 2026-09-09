using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ZodiacNativeDataTests(TestPaths paths)
{
    private static readonly int[] ExpectedCellRails = [0x100];

    [Fact]
    public void PalmResource_IsReadFromDirectoryButUnknownExecutableTablesAreRejected()
    {
        var payload = ZodiacNativeFixture.Image();
        var prc = ZodiacNativeFixture.Prc(payload);
        var resource = ZodiacNativeData.ReadArmResource(prc, TestContext.Current.CancellationToken);
        Assert.Equal(payload, resource.Image);
        Assert.Equal(90, resource.Offset);
        Assert.Equal(prc.Length - 90, resource.Size);
        Assert.Throws<NotSupportedException>(() => ZodiacNativeData.Parse(prc, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => ZodiacNativeData.ReadArmResource(prc.AsSpan(0, 88), TestContext.Current.CancellationToken));
        BinaryPrimitives.WriteUInt32BigEndian(prc.AsSpan(84, 4), uint.MaxValue);
        Assert.Throws<InvalidDataException>(() => ZodiacNativeData.ReadArmResource(prc, TestContext.Current.CancellationToken));
        Assert.Throws<OperationCanceledException>(() => ZodiacNativeData.Parse([], new CancellationToken(true)));
    }

    [Fact]
    public void NativeLevel_PreservesCellAliasesSignedCoordinatesAndHandlerProvenance()
    {
        var image = ZodiacNativeFixture.Image();
        var level = ZodiacNativeData.ReadLevel(image, 0, 0x40, token: TestContext.Current.CancellationToken);
        Assert.Equal(2, level.Width);
        Assert.Equal(1, level.Height);
        var rail = Assert.Single(level.Rails);
        Assert.Equal("line", rail.Kind);
        Assert.Equal(new ZodiacNativeData.Point(-10, 20, 30), rail.P0);
        Assert.Equal(0x203u, rail.Flags);
        Assert.Equal(ExpectedCellRails, level.CellRails[0]);
        Assert.Equal(level.CellRails[0], level.CellRails[1]);
        Assert.Equal(image.AsSpan(0x100, 48).ToArray(), rail.Data);
        Assert.Null(level.Mask);
    }

    [Theory]
    [InlineData(0xEC, 0xE8)] // self-cycle
    [InlineData(0xEC, 0xF1)] // unaligned next pointer
    [InlineData(0xE8, 0xFFFFFC)] // rail outside source
    [InlineData(0x100, 0x12345)] // unverified handler
    [InlineData(0x80, 129)] // excessive grid width
    public void NativeLevel_RejectsInvalidGraphsAndBounds(int offset, uint value)
    {
        var image = ZodiacNativeFixture.Image();
        ZodiacCorpus.Word(image, offset, value);
        Assert.Throws<InvalidDataException>(() => ZodiacNativeData.ReadLevel(image, 0, 0x40, token: TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Occlusion_UsesLowBitFirstRowsAndFourElementPlacement()
    {
        var objects = new byte[12];
        objects[2] = 32;
        objects[3] = 32;
        objects[4] = 1;
        objects[5] = 1;
        var elements = new byte[64];
        elements[32] = 1;
        elements[63] = 128;

        ZodiacNativeData.Block Block(string name, byte[] data)
        {
            return new ZodiacNativeData.Block(name, 0, data.Length, false, data);
        }

        var mask = new ZodiacNativeData.Occlusion(0, 64, 64,
        [
            Block("map", [0, 0]), Block("objects", objects), Block("grids", [0, 0]),
            Block("metas", [1, 0, 1, 0, 1, 0, 1, 0]), Block("elements", elements)
        ]);
        var rgba = ZodiacNativeData.RenderOcclusion(mask, TestContext.Current.CancellationToken);
        int[] covered = [0, 15 * 64 + 15, 16, 15 * 64 + 31, 16 * 64, 31 * 64 + 15, 16 * 64 + 16, 31 * 64 + 31];
        Assert.Equal(8, Enumerable.Range(0, 4096).Count(i => rgba[i * 4 + 3] == 255));
        foreach (var pixel in covered)
        {
            Assert.Equal(new byte[] { 255, 255, 255, 255 }, rgba.AsSpan(pixel * 4, 4).ToArray());
        }

        Assert.Throws<OperationCanceledException>(() =>
            ZodiacNativeData.RenderOcclusion(mask, new CancellationToken(true)));
    }

    [Fact]
    public void Occlusion_UsesStoredRowStrideAndTerminatesAtSourceFlag()
    {
        var objects = new byte[24];
        objects[2] = 32;
        objects[3] = 64;
        objects[4] = 2;
        objects[5] = 1;
        objects[12] = 32;
        objects[14] = 64;
        objects[15] = 32;
        objects[16] = 1;
        objects[17] = 1;
        var elements = new byte[64];
        elements.AsSpan(32).Fill(255);
        var metas = new byte[16];
        for (var i = 8; i < 16; i += 2)
        {
            metas[i] = 1;
        }

        ZodiacNativeData.Block Block(string name, byte[] data)
        {
            return new ZodiacNativeData.Block(name, 0, data.Length, false, data);
        }

        var mask = new ZodiacNativeData.Occlusion(0, 64, 64,
        [
            Block("map", [0, 0]), Block("objects", objects), Block("grids", [0, 0, 1, 0, 1, 0]), Block("metas", metas),
            Block("elements", elements)
        ]);
        var rgba = ZodiacNativeData.RenderOcclusion(mask, TestContext.Current.CancellationToken);
        Assert.Equal((byte)0, rgba[(0 * 64 + 0) * 4 + 3]);
        Assert.Equal((byte)255, rgba[(32 * 64 + 0) * 4 + 3]);
        Assert.Equal((byte)0, rgba[(0 * 64 + 32) * 4 + 3]);
        Assert.Equal(1024, Enumerable.Range(0, 4096).Count(i => rgba[i * 4 + 3] == 255));
        var negative = mask with { Blocks = [Block("map", [0, 128]), .. mask.Blocks.Skip(1)] };
        Assert.All(ZodiacNativeData.RenderOcclusion(negative, token: TestContext.Current.CancellationToken), value => Assert.Equal((byte)0, value));
    }

    [Fact]
    public void DepthProfile_UsesSignedPiecewiseThresholdsAndDeclinesUnownedLookahead()
    {
        var profile = new ZodiacNativeData.DepthProfile(0, 0, 10, -20,
            [new ZodiacNativeData.DepthStep(10, 10), new ZodiacNativeData.DepthStep(10, -5)], []);
        Assert.True(profile.TryEvaluate(9, 100, out var belowStart));
        Assert.False(belowStart);
        Assert.True(profile.TryEvaluate(15, -16, out var below));
        Assert.False(below);
        Assert.True(profile.TryEvaluate(15, -15, out var on));
        Assert.True(on);
        Assert.True(profile.TryEvaluate(25, -12, out var descending));
        Assert.True(descending);
        Assert.True(profile.TryEvaluate(25, -13, out var tooLow));
        Assert.False(tooLow);
        Assert.False(profile.TryEvaluate(30, 100, out _));
    }

    [Fact]
    public void Corpus_AllNativeCellsAndRailBodiesMatchGbaAndIndependentAggregate()
    {
        var source = ZodiacNativeData.Parse(ZodiacCorpus.ReadPrc(paths), TestContext.Current.CancellationToken);
        var gba = ZodiacCorpus.ReadGbaRom(paths);
        Assert.Equal(9, source.Levels.Count);
        Assert.Equal(2032060, source.ArmImage.Length);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var cells = 0;
        var nodes = 0;
        var rails = 0;
        foreach (var level in source.Levels)
        {
            var parent = 0xB0D98 + level.Index * 60;
            var header = Offset(gba, parent + 52);
            Assert.Equal(gba.AsSpan(Offset(gba, header + 8), level.CellGrid.Data.Length).ToArray(),
                level.CellGrid.Data);
            Assert.Equal(gba.AsSpan(Offset(gba, header + 12), level.CellRecords.Data.Length).ToArray(),
                level.CellRecords.Data);
            var byOffset = level.Rails.ToDictionary(rail => rail.Offset);
            for (var cell = 0; cell < level.CellRails.Count; cell++)
            {
                var record = BinaryPrimitives.ReadUInt16LittleEndian(level.CellGrid.Data.AsSpan(cell * 2, 2));
                var first = BinaryPrimitives.ReadUInt16LittleEndian(level.CellRecords.Data.AsSpan(record * 12 + 8, 2));
                var expected = new List<byte[]>();
                if (first != ushort.MaxValue)
                {
                    var node = Offset(gba, header + 28) + first * 8;
                    do
                    {
                        if (Word(gba, node) != 0)
                        {
                            expected.Add(gba.AsSpan(Offset(gba, node) + 8, 40).ToArray());
                        }

                        node = Word(gba, node + 4) == 0 ? 0 : Offset(gba, node + 4);
                    } while (node != 0);
                }

                Assert.Equal(expected.Count, level.CellRails[cell].Length);
                for (var i = 0; i < expected.Count; i++)
                {
                    Assert.Equal(expected[i], byOffset[level.CellRails[cell][i]].Data.AsSpan(8, 40).ToArray());
                }
            }

            foreach (var rail in level.Rails)
            {
                digest.AppendData(rail.Data.AsSpan(8));
            }

            cells += level.Width * level.Height;
            nodes += level.RailNodes.Data.Length / 8;
            rails += level.Rails.Count;
        }

        Assert.Equal(15065, cells);
        Assert.Equal(7304, nodes);
        Assert.Equal(2139, rails);
        Assert.Equal("1aa0d0ad17c5cf5f8def0c59346728304644821e772a347ba2504c69448debf5",
            Convert.ToHexStringLower(digest.GetHashAndReset()));
    }

    [Fact]
    public void Corpus_AllEightOcclusionMasksMatchExistingGbaRendererCoverage()
    {
        var source = ZodiacNativeData.Parse(ZodiacCorpus.ReadPrc(paths), TestContext.Current.CancellationToken);
        var gba = ZodiacCorpus.ReadGbaRom(paths);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var bytes = 0;
        var masks = 0;
        foreach (var level in source.Levels.Where(level => level.Mask != null))
        {
            var mask = level.Mask!;
            foreach (var block in mask.Blocks)
            {
                digest.AppendData(block.Data);
                bytes += block.Data.Length;
            }

            var parent = 0xB0D98 + level.Index * 60;
            var gbaLevel = new GbaLaterLevelArt.LaterLevel(level.Index, Offset(gba, parent + 56), parent,
                mask.Width, mask.Height, mask.Width / 64, mask.Height / 64, GbaLaterLevelArt.AlwaysCompressed);
            var expected = GbaLaterLevelArt.RenderOcclusionMask(gba, gbaLevel);
            Assert.NotNull(expected);
            var actual = ZodiacNativeData.RenderOcclusion(mask, TestContext.Current.CancellationToken);
            var expectedCoverage = new byte[mask.Width * mask.Height];
            var actualCoverage = new byte[expectedCoverage.Length];
            for (var i = 0; i < expectedCoverage.Length; i++)
            {
                expectedCoverage[i] = expected.Value.Rgba[i * 4] == 0xE6 ? (byte)1 : (byte)0;
                actualCoverage[i] = actual[i * 4 + 3] == 255 ? (byte)1 : (byte)0;
            }

            Assert.Equal(SHA256.HashData(expectedCoverage), SHA256.HashData(actualCoverage));
            masks++;
        }

        Assert.Equal(8, masks);
        Assert.Equal(717306, bytes);
        Assert.Equal("55c24296ef0133d3af0de77c233e09308d39280959021176adeb122b26dfe8dd",
            Convert.ToHexStringLower(digest.GetHashAndReset()));
    }

    [Fact]
    public void Corpus_DepthProfilesCloseAtPointCountsAndMatchGbaSourceBytes()
    {
        var source = ZodiacNativeData.Parse(ZodiacCorpus.ReadPrc(paths), TestContext.Current.CancellationToken);
        var gba = ZodiacCorpus.ReadGbaRom(paths);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var profiles = 0;
        var bytes = 0;
        foreach (var level in source.Levels.Where(level => level.Mask != null))
        {
            var mask = level.Mask!;
            Assert.NotNull(mask.DepthTable);
            Assert.NotNull(mask.DepthProfiles);
            var table = Offset(gba, 0xB0D98 + level.Index * 60 + 56);
            var depth = mask.DepthTable;
            Assert.Equal(gba.AsSpan(Offset(gba, table + 20), depth.Data.Length).ToArray(), depth.Data);
            digest.AppendData(depth.Data);
            bytes += depth.Data.Length;
            profiles += mask.DepthProfiles.Count;
            foreach (var profile in mask.DepthProfiles)
            {
                Assert.Equal(2 + (profile.Steps.Count + 1) * 4, profile.Data.Length);
                Assert.Equal(depth.Data.AsSpan(profile.RelativeOffset, profile.Data.Length).ToArray(), profile.Data);
            }
        }

        Assert.Equal(725, profiles);
        Assert.Equal(10286, bytes);
        Assert.Equal("18f66266c3a80afed55219e532b49887d454aa74310a6271b52bf6024b05bd6f",
            Convert.ToHexStringLower(digest.GetHashAndReset()));
        var zoo = source.Levels.Single(level => level.Name == "zoo").Mask!;
        Assert.Equal(2274, zoo.Blocks[1].Data.Length / 12);
        Assert.Equal((byte)1, zoo.Blocks[1].Data[2273 * 12 + 5]);
    }

    private static uint Word(byte[] data, int at)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at, 4));
    }

    private static int Offset(byte[] data, int at)
    {
        return checked((int)(Word(data, at) - 0x08000000));
    }
}