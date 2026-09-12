using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Gbc;

namespace NeversoftMultitool.Tests.Core.Formats.Gbc;

public sealed class GbcThps2HeightProfilesTests(TestPaths paths)
{
    [Fact]
    public void FourHeightPrefixesRetainIndependentBoundariesAndAuthoredCameraSources()
    {
        var rom = Rom();
        var catalog = GbcThps2HeightProfiles.Load(rom);
        using var golden = Golden();
        Assert.Equal(GbcThps2HeightProfiles.SupportedSha256, golden.RootElement.GetProperty("romSha256").GetString());
        Assert.Equal([0, 2, 4, 6], catalog.Levels.Select(value => value.GlobalLevel));
        Assert.Equal([2824, 2400, 3480, 4304], catalog.Levels.Select(value => value.WordCount));
        Assert.Equal(golden.RootElement.GetProperty("contractAddresses").EnumerateArray().Select(value => value.GetUInt16()),
            GbcThps2HeightProfiles.NativeAddresses);
        Assert.Equal(GbcThps2HeightProfiles.NativeAddresses.Concat(
                golden.RootElement.GetProperty("cameraWrapperInputs").EnumerateArray().Select(value => value.GetUInt16())),
            GbcThps2HeightProfiles.WrapperAddresses);
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Selector];
            Check(expected.GetProperty("selection"), level.Selection);
            Check(expected.GetProperty("root"), level.Root);
            Check(expected.GetProperty("profile"), level.Data);
            Check(expected.GetProperty("boundaryPointer"), level.BoundaryPointer);
            Check(expected.GetProperty("followingCountedRecord"), level.FollowingRecord);
            Check(expected.GetProperty("followingPointer"), level.OppositeDirectionPointer);
            Check(expected.GetProperty("scriptPointer"), level.CameraScriptPointer);
            Check(expected.GetProperty("script"), level.CameraScript);
            Check(expected.GetProperty("cameraCommand"), level.CameraCommand);
            Assert.Equal(expected.GetProperty("followingRecordCount").GetInt32(), level.FollowingRecordCount);
            Assert.Equal(level.FollowingRecord.Address, level.Data.Address + level.Data.Bytes);
            Assert.Equal(level.FollowingRecordCount, catalog.ReadSource(level.FollowingRecord)[0]);
            Assert.Equal(1 + level.FollowingRecordCount * 4, level.FollowingRecord.Bytes);
            var opposite = catalog.ReadSource(level.OppositeDirectionPointer);
            Assert.Equal(level.Data.Bank, opposite[0]);
            Assert.Equal(level.FollowingRecord.Address + level.FollowingRecord.Bytes,
                BinaryPrimitives.ReadUInt16LittleEndian(opposite.AsSpan(1)));
            Assert.Equal(expected.GetProperty("authoredCameraBounds").EnumerateArray().Select(value => value.GetUInt16()),
                new[] { level.AuthoredCameraBounds.MinimumY, level.AuthoredCameraBounds.MaximumY,
                    level.AuthoredCameraBounds.MinimumX, level.AuthoredCameraBounds.MaximumX });
            Assert.Equal(level.GlobalLevel is 2 or 4, level.AuthoredCameraBounds.MaximumX >= level.WordCount);
        }

        Check(golden.RootElement.GetProperty("directConsumer"), catalog.Consumer);
        Check(golden.RootElement.GetProperty("cameraWrapper"), catalog.Wrapper);
        Check(golden.RootElement.GetProperty("mapper"), catalog.Mapper);
        Check(golden.RootElement.GetProperty("boundaryConsumer"), catalog.BoundaryConsumer);
        Check(golden.RootElement.GetProperty("cameraCommandConsumer"), catalog.CameraConsumer);
        Check(golden.RootElement.GetProperty("stageScriptSelector"), catalog.StageScriptSelector);
        Check(golden.RootElement.GetProperty("cameraCommandDispatch"), catalog.CameraCommandDispatch);
        return;

        void Check(JsonElement expected, GbcThps2HeightProfiles.Source source)
        {
            Assert.Equal(expected.GetProperty("bank").GetInt32(), source.Bank);
            Assert.Equal(expected.GetProperty("address").GetUInt16(), source.Address);
            Assert.Equal(expected.GetProperty("romOffset").GetInt32(), source.RomOffset);
            Assert.Equal(expected.GetProperty("bytes").GetInt32(), source.Bytes);
            Assert.Equal(expected.GetProperty("sha256").GetString(), source.Sha256);
            Assert.Equal(Bytes(expected, "sourceHex"), catalog.ReadSource(source));
            Assert.Equal(rom.AsSpan(source.RomOffset, source.Bytes).ToArray(), catalog.ReadSource(source));
        }
    }

    [Fact]
    public void All13008CanonicalWordsMatchOriginalInstructionQueryResults()
    {
        var catalog = GbcThps2HeightProfiles.Load(Rom());
        using var golden = Golden();
        Assert.Equal(13008, golden.RootElement.GetProperty("allPrefixQueries").GetInt32());
        Assert.Equal(757588, golden.RootElement.GetProperty("originalQueryInstructions").GetInt32());
        Assert.Equal(0, golden.RootElement.GetProperty("nativeCallBoundaries").GetInt32());
        var calls = 0;
        foreach (var level in catalog.Levels)
        {
            var expected = golden.RootElement.GetProperty("levels")[level.Selector];
            var words = new byte[level.Data.Bytes];
            for (var index = 0; index < level.WordCount; index++)
            {
                var sample = catalog.Query(level.GlobalLevel, index, TestContext.Current.CancellationToken);
                Assert.Equal(level.GlobalLevel, sample.GlobalLevel);
                Assert.Equal(level.Selector, sample.Selector);
                Assert.Equal(index, sample.CanonicalIndex);
                Assert.Equal(index, sample.WorldX);
                Assert.Equal(index * 2, sample.ByteOffset);
                Assert.Equal(level.Data, sample.Data);
                Assert.Equal(level.Data.Address + index * 2, sample.SourceAddress);
                Assert.Equal(level.Data.RomOffset + index * 2, sample.SourceRomOffset);
                BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan(index * 2), sample.Word);
                calls++;
            }

            Assert.Equal(Bytes(expected.GetProperty("profile"), "sourceHex"), words);
            Assert.Equal(expected.GetProperty("originalQueryWordsSha256").GetString(), Hash(words));
        }

        Assert.Equal(13008, calls);
    }

    [Fact]
    public void All52OriginalEdgeAndWrapperCasesRetainStateRegistersWritesAndOwnership()
    {
        var catalog = GbcThps2HeightProfiles.Load(Rom());
        using var golden = Golden();
        Assert.Equal(52, golden.RootElement.GetProperty("edgeAndWrapperQueries").GetInt32());
        var ordinal = 0;
        var supported = 0;
        var rejected = 0;
        var wrappers = 0;
        var aliases = 0;
        var observedFlags = new HashSet<byte>();
        foreach (var row in golden.RootElement.GetProperty("cases").EnumerateArray())
        {
            var input = golden.RootElement.GetProperty("caseInputs")[ordinal++];
            var state = Bytes(input, "beforeControlHex");
            var unchanged = (byte[])state.Clone();
            var actualBank = input.GetProperty("beforeRomBank").GetByte();
            var reference = row.GetProperty("result");
            var wrapper = row.GetProperty("entry").GetUInt16() == 0x2E64;
            var worldX = reference.GetProperty("worldX").GetUInt16();
            if (!reference.GetProperty("owned").GetBoolean())
            {
                Assert.False(wrapper);
                Assert.Throws<ArgumentOutOfRangeException>(() => catalog.QueryNative(state, worldX, actualBank));
                Assert.Equal(unchanged, state);
                rejected++;
                continue;
            }

            var result = wrapper
                ? catalog.QueryFromObject(state, actualBank, TestContext.Current.CancellationToken)
                : catalog.QueryNative(state, row.GetProperty("inputHL").GetUInt16(), actualBank,
                    TestContext.Current.CancellationToken);
            var expectedState = (byte[])state.Clone();
            Bytes(reference, "finalControlHex").CopyTo(expectedState, 0);
            Assert.Equal(unchanged, state);
            Assert.Equal(expectedState, result.State.NativeControl);
            Assert.Equal(reference.GetProperty("romBank").GetByte(), result.State.RomBank);
            Assert.Equal(wrapper, result.UsesCameraWrapper);
            Assert.Equal(worldX, result.Sample.WorldX);
            Assert.Equal(reference.GetProperty("word").GetUInt16(), result.Sample.Word);
            Assert.Equal(reference.GetProperty("sourceAddress").GetUInt16(), result.Sample.SourceAddress);
            Assert.Equal(reference.GetProperty("byteOffset").GetInt32(), result.Sample.ByteOffset);
            Assert.Equal(result.Sample.ByteOffset / 2, result.Sample.CanonicalIndex);
            var registers = reference.GetProperty("registers");
            Assert.Equal(new GbcThps2HeightProfiles.Registers(registers.GetProperty("A").GetByte(),
                    registers.GetProperty("F").GetByte(), registers.GetProperty("BC").GetUInt16(),
                    registers.GetProperty("DE").GetUInt16(), registers.GetProperty("HL").GetUInt16()),
                result.Registers);
            Assert.Equal(reference.GetProperty("orderedWrites").EnumerateArray().Select(value =>
                    new GbcThps2HeightProfiles.NativeWrite(value[0].GetUInt16(), value[1].GetUInt16(), value[2].GetByte())),
                result.OrderedWrites);
            Assert.Equal(12, result.OrderedWrites.Count);
            var reads = reference.GetProperty("originalSampleReads");
            Assert.Equal(result.Sample.Data.Bank, reads[0][1].GetInt32());
            Assert.Equal(result.Sample.SourceAddress, reads[0][2].GetUInt16());
            Assert.Equal(result.Sample.SourceAddress + 1, reads[1][2].GetUInt16());
            Assert.Equal(result.Sample.Word & 255, reads[0][3].GetByte());
            Assert.Equal(result.Sample.Word >> 8, reads[1][3].GetByte());
            observedFlags.Add(result.Registers.F);
            wrappers += wrapper ? 1 : 0;
            aliases += worldX >= 0x8000 ? 1 : 0;
            supported++;
        }

        Assert.Equal(52, ordinal);
        Assert.Equal(46, supported);
        Assert.Equal(6, rejected);
        Assert.Equal(12, wrappers);
        Assert.Equal(8, aliases);
        Assert.Contains((byte)0x80, observedFlags);
        Assert.Contains((byte)0x20, observedFlags);
        Assert.Contains((byte)0, observedFlags);
    }

    [Fact]
    public void BoundsCancellationAndDefensiveOwnershipRejectWithoutMutatingCallerState()
    {
        var rom = Rom();
        var catalog = GbcThps2HeightProfiles.Load(rom);
        var source = catalog.Levels[0].Data;
        var original = catalog.ReadSource(source);
        var copy = catalog.ReadSource(source);
        copy[0] ^= 1;
        Assert.Equal(original, catalog.ReadSource(source));
        Assert.Throws<ArgumentException>(() => catalog.ReadSource(source with { Bytes = source.Bytes + 2 }));
        Assert.Throws<ArgumentNullException>(() => catalog.ReadSource(null!));
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps2HeightProfiles.Level>)catalog.Levels)[0] = catalog.Levels[1]);
        Assert.Throws<NotSupportedException>(() => ((IList<ushort>)GbcThps2HeightProfiles.NativeAddresses)[0] = 0);
        foreach (var global in new[] { -1, 1, 3, 5, 7 })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Query(global, 0));
        }

        foreach (var level in catalog.Levels)
        {
            foreach (var index in new[] { -1, level.WordCount, 0x8000, 0x8000 + level.WordCount - 1, int.MaxValue })
            {
                Assert.Throws<ArgumentOutOfRangeException>(() => catalog.Query(level.GlobalLevel, index));
            }

            byte[] state = [0xA5, 0x5A, 5, (byte)level.Selector, 0x7D];
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.QueryNative(state, (ushort)level.WordCount, 71));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.QueryNative(state, (ushort)(0x8000 + level.WordCount), 71));
            Assert.Throws<ArgumentOutOfRangeException>(() => catalog.QueryNative(state, 0xFFFF, 71));
            Assert.Equal(new byte[] { 0xA5, 0x5A, 5, (byte)level.Selector, 0x7D }, state);
        }

        Assert.Throws<ArgumentException>(() => catalog.QueryNative(new byte[4], 0, 5));
        Assert.Throws<ArgumentException>(() => catalog.QueryNative(new byte[6], 0, 5));
        Assert.Throws<ArgumentException>(() => catalog.QueryFromObject(new byte[8], 5));
        Assert.Throws<ArgumentException>(() => catalog.QueryFromObject(new byte[10], 5));
        byte[] control = [0xA5, 0x5A, 5, 0, 0x7D];
        Assert.Throws<ArgumentOutOfRangeException>(() => catalog.QueryNative(control, 0, 128));
        foreach (var selector in new byte[] { 4, 255 })
        {
            var invalid = (byte[])control.Clone();
            invalid[3] = selector;
            Assert.Throws<InvalidDataException>(() => catalog.QueryNative(invalid, 0, 71));
        }

        var invalidShadow = (byte[])control.Clone();
        invalidShadow[2] = 128;
        Assert.Throws<InvalidDataException>(() => catalog.QueryNative(invalidShadow, 0, 71));
        Assert.Throws<OperationCanceledException>(() => catalog.Query(0, 0, new(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.QueryNative(control, 0, 5, new(true)));
        Assert.Throws<OperationCanceledException>(() => catalog.QueryFromObject(new byte[9], 5, new(true)));
        var result = catalog.QueryNative(control, 0, 71);
        var before = result.State.CopyNativeControl();
        Array.Fill(control, (byte)0xFF);
        Array.Fill(result.State.CopyNativeControl(), (byte)0);
        Assert.Equal(before, result.State.NativeControl);
        Assert.Throws<NotSupportedException>(() => ((IList<byte>)result.State.NativeControl)[0] = 0);
        Assert.Throws<NotSupportedException>(() => ((IList<GbcThps2HeightProfiles.NativeWrite>)result.OrderedWrites).Clear());
        rom[source.RomOffset] ^= 1;
        Assert.Equal(original, catalog.ReadSource(source));
        Assert.Equal(source.Sha256, Hash(catalog.ReadSource(source)));
        Assert.Throws<InvalidDataException>(() => GbcThps2HeightProfiles.Load(rom));
        Assert.Throws<InvalidDataException>(() => GbcThps2HeightProfiles.Load(new byte[32]));
        Assert.Throws<OperationCanceledException>(() => GbcThps2HeightProfiles.Load(rom, new(true)));
    }

    private byte[] Rom()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 2 (GBC - Variants)", "game.gbc");
        Assert.SkipWhen(path is null, "THPS2 GBC cartridge not available");
        return File.ReadAllBytes(path);
    }

    private JsonDocument Golden() => JsonDocument.Parse(File.ReadAllBytes(
        Path.Combine(paths.GoldenFilesDir!, "GbcThps2HeightProfiles.json")));
    private static byte[] Bytes(JsonElement value, string property) => Convert.FromHexString(value.GetProperty(property).GetString()!);
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
