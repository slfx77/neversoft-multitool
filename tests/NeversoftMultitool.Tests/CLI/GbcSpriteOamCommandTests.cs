using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Gbc;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcSpriteOamCommandTests(TestPaths paths)
{
    [Fact]
    public void Thps1NativeAndAbnormalCallsPreserveOriginalStateWritesOwnershipAndSeparateHardwarePlane()
    {
        using var runtime = Golden("GbcThps1OamRuntime.json");
        using var pixels = Golden("GbcThps1OamPixels.json");
        var source = runtime.RootElement;
        var nativePixels = pixels.RootElement.GetProperty("cases")[0];
        var vram = Changes(Hex(pixels.RootElement, "vramSeedHex"), nativePixels.GetProperty("vramChangesFromSeed"));
        var addresses = GbcThps1OamAssembler.StateSegments.SelectMany(segment => Enumerable.Range(segment.Address, segment.Bytes)).ToArray();
        foreach (var row in new[] { source.GetProperty("cases")[0], Find(source, "first_pool_exact40") })
        {
            var before = Changes(Hex(source, "seedControlHex"), row.GetProperty("beforeChangesFromSeed"));
            var expected = Changes(before, row.GetProperty("nativeChanges"));
            var (wram, hram) = Expand(addresses, before);
            WithInputs(1, wram, hram, vram, Hex(nativePixels, "paletteHex"), Hex(nativePixels, "oamHex"), inputs =>
            {
                Assert.Equal(0, Run(inputs));
                using var manifest = ReadManifest(inputs.Output);
                var root = manifest.RootElement;
                Assert.Equal("thps1-gbc", S(root, "titleId"));
                Assert.Equal(expected, Hex(root.GetProperty("after"), "contractHex"));
                Assert.Equal(I(row.GetProperty("afterRegisters"), "PC"), I(root, "nativeReturnAddress"));
                Assert.Equal(I(row.GetProperty("afterRegisters"), "SP") - I(row.GetProperty("beforeRegisters"), "SP"), I(root, "stackPointerDelta"));
                var packed = Hex(row, "originalContractWritesHex");
                var writes = root.GetProperty("orderedWrites");
                Assert.Equal(packed.Length / 5, writes.GetArrayLength());
                for (var index = 0; index < writes.GetArrayLength(); index++)
                {
                    Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(index * 5)), I(writes[index], "instructionAddress"));
                    Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(packed.AsSpan(index * 5 + 2)), I(writes[index], "address"));
                    Assert.Equal(packed[index * 5 + 4], I(writes[index], "value"));
                }

                CheckState(inputs, root, addresses, expected);
                CheckArtifacts(inputs, root);
                var emissions = root.GetProperty("emissions");
                Assert.Equal(row.GetProperty("pieces").GetArrayLength(), emissions.GetArrayLength());
                for (var index = 0; index < emissions.GetArrayLength(); index++)
                {
                    var piece = row.GetProperty("pieces")[index];
                    var owner = emissions[index].GetProperty("owner");
                    Assert.Equal(I(piece, "objectAddress"), I(owner, "objectAddress"));
                    Assert.Equal(I(piece, "sourceAddress"), I(owner, "pieceAddress"));
                    Assert.Equal(index, I(emissions[index], "oamIndex"));
                    var finalOwner = root.GetProperty("finalOamOwners")[index];
                    Assert.Equal(I(owner, "objectAddress"), I(finalOwner, "objectAddress"));
                    Assert.Equal(I(owner, "pieceAddress"), I(finalOwner, "pieceAddress"));
                    Assert.Equal(I(owner, "frameIndex"), I(finalOwner, "frameIndex"));
                }

                var rasters = root.GetProperty("rasters");
                Assert.Equal(2, rasters.GetArrayLength());
                CheckRaster(inputs, rasters[1], S(nativePixels.GetProperty("expected"), "rgbaSha256"));
                if (S(row, "outcome") == "returnedToCaller")
                {
                    CheckRaster(inputs, rasters[0], S(nativePixels.GetProperty("expected"), "rgbaSha256"));
                }
                else
                {
                    Assert.Equal("FirstPoolCapacityReturnsThroughSavedC027", S(root, "outcome"));
                    Assert.Equal(0xC027, I(root, "nativeReturnAddress"));
                    Assert.Equal(-2, I(root, "stackPointerDelta"));
                }
            });
        }
    }

    [Fact]
    public void Thps2BatchResetAndRuntimeTemplateMatchIndependentOriginalCalls()
    {
        using var golden = Golden("GbcThps2Oam.json");
        var source = golden.RootElement;
        var addresses = source.GetProperty("contractAddresses").EnumerateArray().Select(value => value.GetInt32()).ToArray();
        foreach (var name in new[] { "groups-1-1-1", "runtime-1-0" })
        {
            var row = Find(source, name);
            var before = PairChanges(Hex(source, "baseContractHex"), row.GetProperty("initialChanges"));
            var expected = PairChanges(before, row.GetProperty("expectedChanges"));
            var (wram, hram) = Expand(addresses, before);
            var runtime = row.GetProperty("runtimeFrameHex");
            if (runtime.ValueKind != JsonValueKind.Null) Convert.FromHexString(runtime.GetString()!).CopyTo(wram, 0x402);
            WithInputs(2, wram, hram, new byte[16384], new byte[64], null, inputs =>
            {
                Assert.Equal(0, Run(inputs, name.StartsWith("runtime", StringComparison.Ordinal) ? "0xC800" : null));
                using var manifest = ReadManifest(inputs.Output);
                var root = manifest.RootElement;
                Assert.Equal("thps2-gbc", S(root, "titleId"));
                Assert.Equal(JsonValueKind.Null, root.GetProperty("nativeReturnAddress").ValueKind);
                CheckState(inputs, root, addresses, expected);
                CheckWrites(row.GetProperty("orderedWrites"), root.GetProperty("orderedWrites"));
                Assert.Equal(row.GetProperty("pieceVisits").EnumerateArray().Select(value => value.GetInt32()),
                    root.GetProperty("visitedPieceAddresses").EnumerateArray().Select(value => value.GetInt32()));
                CheckArtifacts(inputs, root);
                if (name.StartsWith("groups", StringComparison.Ordinal))
                {
                    Assert.Equal(32, root.GetProperty("emissions").GetArrayLength());
                    Assert.Equal(0xDE40, I(root, "pieceCursorBeforeTail"));
                    var owners = root.GetProperty("finalOamOwners");
                    Assert.All(owners.EnumerateArray().Take(16), owner => Assert.Equal(0xCB0C, I(owner, "objectAddress")));
                    Assert.All(owners.EnumerateArray().Skip(16), owner => Assert.Equal(JsonValueKind.Null, owner.ValueKind));
                }
                else
                {
                    var template = root.GetProperty("draws")[0].GetProperty("template");
                    Assert.Equal("initialMappedWramSnapshot", S(template, "storage"));
                    Assert.Equal(Hex(row, "runtimeFrameHex"), File.ReadAllBytes(Path.Combine(inputs.Output, S(template.GetProperty("artifact"), "path"))));
                }
            });
        }
    }

    [Fact]
    public void Thps2NativeHelperAtNonzeroCursorKeepsPriorHardwareAndCurrentShadowDistinct()
    {
        using var golden = Golden("GbcSpritePlane.json");
        var source = golden.RootElement;
        var frame = source.GetProperty("native").EnumerateArray().Single(value => I(value, "frame") == 3900);
        var helper = frame.GetProperty("helperCalls")[1];
        var addresses = source.GetProperty("contractAddresses").EnumerateArray().Select(value => value.GetInt32()).ToArray();
        var (wram, hram) = Expand(addresses, Hex(helper, "inputContractHex"));
        WithInputs(2, wram, hram, Hex(frame, "vramHex"), Hex(frame, "objectPaletteHex"), Hex(frame, "hardwareOamHex"), inputs =>
        {
            var command = GbcSpriteOamCommand.Create();
            Assert.NotEmpty(command.Parse([inputs.Rom, "--wram", inputs.Wram]).Errors);
            var parsed = command.Parse([inputs.Rom, "--wram", inputs.Wram, "--hram", inputs.Hram,
                "--vram", inputs.Vram, "--palette", inputs.Palette, "--wram-bank", "1",
                "--hardware-oam", inputs.Hardware!, "--object", I(helper, "objectAddress").ToString(),
                "--cursor", I(helper, "cursor").ToString(), "-o", inputs.Output]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, parsed.InvokeAsync().GetAwaiter().GetResult());
            using var manifest = ReadManifest(inputs.Output);
            var root = manifest.RootElement;
            CheckState(inputs, root, addresses, Hex(helper, "outputContractHex"));
            CheckWrites(helper.GetProperty("orderedWrites"), root.GetProperty("orderedWrites"));
            Assert.Equal(Hex(frame, "shadowOamHex"), File.ReadAllBytes(Path.Combine(inputs.Output, "after-shadow-oam.bin")));
            Assert.Equal(Hex(frame, "hardwareOamHex"), File.ReadAllBytes(Path.Combine(inputs.Output, "supplied-hardware-oam.bin")));
            var rasters = root.GetProperty("rasters");
            Assert.Equal("assembledShadow", S(rasters[0], "label"));
            Assert.Equal("suppliedHardware", S(rasters[1], "label"));
            Assert.NotEqual(S(rasters[0], "oamSha256"), S(rasters[1], "oamSha256"));
            CheckRaster(inputs, rasters[1], S(frame, "spritePlaneRgbaSha256"));
            CheckArtifacts(inputs, root);
        });
    }

    [Fact]
    public void AllInputSizesBanksSelectorsAndCancellationFailBeforePublication()
    {
        WithInputs(2, new byte[8192], new byte[5], new byte[16384], new byte[64], new byte[160], inputs =>
        {
            foreach (var path in inputs.Paths)
            {
                var original = File.ReadAllBytes(path);
                File.WriteAllBytes(path, original.AsSpan(1).ToArray());
                Assert.Equal(1, Run(inputs));
                Assert.False(Directory.Exists(inputs.Output));
                File.WriteAllBytes(path, original);
            }

            foreach (var bank in new[] { 0, 2, 7 })
            {
                Assert.Equal(1, Run(inputs, bank: bank));
                Assert.False(Directory.Exists(inputs.Output));
            }

            foreach (var obj in new[] { "0xC801", "70000", "0xGG" })
            {
                Assert.Equal(1, Run(inputs, obj));
                Assert.False(Directory.Exists(inputs.Output));
            }

            Assert.Equal(1, Run(inputs, cursor: "65536"));
            Assert.Throws<OperationCanceledException>(() => Run(inputs, token: new CancellationToken(true)));
            Assert.False(Directory.Exists(inputs.Output));
            var changed = File.ReadAllBytes(inputs.Rom);
            changed[^1] ^= 1;
            File.WriteAllBytes(inputs.Rom, changed);
            Assert.Equal(1, Run(inputs));
            Assert.False(Directory.Exists(inputs.Output));
        });
    }

    [Fact]
    public void LateDestinationAndEveryExplicitInputIncludingSeparateHardwareAreProtected()
    {
        WithInputs(2, new byte[8192], new byte[5], new byte[16384], new byte[64], new byte[160], inputs =>
        {
            Directory.CreateDirectory(inputs.Output);
            var late = Path.Combine(inputs.Output, "gbc-sprite-oam-manifest.json");
            foreach (var source in inputs.Paths)
            {
                var original = File.ReadAllBytes(source);
                File.WriteAllBytes(late, original);
                Assert.Equal(1, Run(inputs));
                Assert.Equal(original, File.ReadAllBytes(source));
                Assert.Equal(original, File.ReadAllBytes(late));
                Assert.Single(Directory.GetFiles(inputs.Output, "*", SearchOption.AllDirectories));
            }

            File.Delete(late);
            Directory.CreateDirectory(late);
            Assert.Equal(1, Run(inputs));
            Assert.Empty(Directory.GetFiles(inputs.Output, "*", SearchOption.AllDirectories));
            var adjacent = Path.Combine(Path.GetDirectoryName(inputs.Hram)!, "before-wram.bin");
            File.WriteAllBytes(adjacent, [3, 1, 4]);
            Assert.Equal(1, Run(inputs with { Output = Path.GetDirectoryName(inputs.Hram)! }));
            Assert.Equal(new byte[] { 3, 1, 4 }, File.ReadAllBytes(adjacent));
            Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(inputs.Hram)!).Length);
        });
    }

    private static int Run(Inputs inputs, string? obj = null, string cursor = "0xDE00", int bank = 1,
        CancellationToken token = default) => GbcSpriteOamCommand.Execute(inputs.Rom, inputs.Wram, inputs.Hram,
        inputs.Vram, inputs.Palette, bank, inputs.Hardware, obj, cursor, inputs.Output, token);

    private void WithInputs(int title, byte[] wram, byte[] hram, byte[] vram, byte[] palette, byte[]? hardware,
        [JetBrains.Annotations.InstantHandle] Action<Inputs> action)
    {
        var game = title == 1 ? "Tony Hawk's Pro Skater (GBC - Variants)" : "Tony Hawk's Pro Skater 2 (GBC - Variants)";
        var source = paths.FindSampleFile(game, "game.gbc");
        Assert.SkipWhen(source is null, "Supported GBC cartridge unavailable");
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-sprite-oam-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var inputs = new Inputs(Store("rom", File.ReadAllBytes(source)), Store("wram", wram), Store("hram", hram),
                Store("vram", vram), Store("palette", palette), hardware is null ? null : Store("hardware", hardware), Path.Combine(root, "export"));
            action(inputs);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-sprite-oam-test-");
        }

        string Store(string role, byte[] bytes)
        {
            var directory = Path.Combine(root, role);
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "input.bin");
            File.WriteAllBytes(path, bytes);
            return path;
        }
    }

    private static void CheckState(Inputs inputs, JsonElement manifest, int[] addresses, byte[] expected)
    {
        Assert.Equal(expected, Hex(manifest.GetProperty("after"), "contractHex"));
        Assert.Equal(Hash(expected), S(manifest.GetProperty("after"), "contractSha256"));
        var wram = File.ReadAllBytes(inputs.Wram);
        var hram = File.ReadAllBytes(inputs.Hram);
        Assert.Equal(wram, File.ReadAllBytes(Path.Combine(inputs.Output, "before-wram.bin")));
        Assert.Equal(hram, File.ReadAllBytes(Path.Combine(inputs.Output, "before-hram.bin")));
        for (var index = 0; index < addresses.Length; index++)
        {
            if (addresses[index] >= 0xFFFA) hram[addresses[index] - 0xFFFA] = expected[index];
            else wram[addresses[index] - 0xC000] = expected[index];
        }
        Assert.Equal(wram, File.ReadAllBytes(Path.Combine(inputs.Output, "after-wram.bin")));
        Assert.Equal(hram, File.ReadAllBytes(Path.Combine(inputs.Output, "after-hram.bin")));
    }

    private static void CheckWrites(JsonElement expected, JsonElement actual)
    {
        Assert.Equal(expected.GetArrayLength(), actual.GetArrayLength());
        for (var index = 0; index < expected.GetArrayLength(); index++)
        {
            Assert.Equal(expected[index][0].GetInt32(), I(actual[index], "instructionAddress"));
            Assert.Equal(expected[index][1].GetInt32(), I(actual[index], "address"));
            Assert.Equal(expected[index][2].GetInt32(), I(actual[index], "value"));
        }
    }

    private static void CheckArtifacts(Inputs inputs, JsonElement manifest)
    {
        var artifacts = manifest.GetProperty("artifacts");
        Assert.Equal(artifacts.GetArrayLength() + 1, Directory.GetFiles(inputs.Output, "*", SearchOption.AllDirectories).Length);
        foreach (var artifact in artifacts.EnumerateArray())
        {
            var bytes = File.ReadAllBytes(Path.Combine(inputs.Output, S(artifact, "path")));
            Assert.Equal(bytes.Length, I(artifact, "bytes"));
            Assert.Equal(Hash(bytes), S(artifact, "sha256"));
        }
        var rom = File.ReadAllBytes(inputs.Rom);
        foreach (var draw in manifest.GetProperty("draws").EnumerateArray())
        foreach (var role in new[] { "rootPointer", "framePointer", "template" })
        {
            var source = draw.GetProperty(role);
            if (S(source, "storage") != "rom") continue;
            var artifact = source.GetProperty("artifact");
            Assert.Equal(rom.AsSpan(I(source, "storageOffset"), I(artifact, "bytes")).ToArray(),
                File.ReadAllBytes(Path.Combine(inputs.Output, S(artifact, "path"))));
        }
        Assert.Equal(Hash(rom), S(manifest, "sourceSha256"));
    }

    private static void CheckRaster(Inputs inputs, JsonElement raster, string expectedHash)
    {
        using var image = Image.Load<Rgba32>(Path.Combine(inputs.Output, S(raster.GetProperty("artifact"), "path")));
        Assert.Equal(160, image.Width);
        Assert.Equal(144, image.Height);
        var rgba = new byte[160 * 144 * 4];
        image.CopyPixelDataTo(rgba);
        Assert.Equal(expectedHash, Hash(rgba));
        Assert.Equal(expectedHash, S(raster, "rgbaSha256"));
    }

    private static (byte[] Wram, byte[] Hram) Expand(int[] addresses, byte[] compact)
    {
        var wram = Enumerable.Range(0, 8192).Select(index => (byte)(index * 37 + 11)).ToArray();
        var hram = new byte[5];
        for (var index = 0; index < addresses.Length; index++)
        {
            if (addresses[index] >= 0xFFFA) hram[addresses[index] - 0xFFFA] = compact[index];
            else wram[addresses[index] - 0xC000] = compact[index];
        }
        return (wram, hram);
    }
    private JsonDocument Golden(string name) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, name)));
    private static JsonDocument ReadManifest(string output) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-sprite-oam-manifest.json")));
    private static JsonElement Find(JsonElement root, string name) => root.GetProperty("cases").EnumerateArray().Single(row => S(row, "name") == name);
    private static string S(JsonElement row, string key) => row.GetProperty(key).GetString()!;
    private static int I(JsonElement row, string key) => row.GetProperty(key).GetInt32();
    private static byte[] Hex(JsonElement row, string key) => Convert.FromHexString(S(row, key));
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static byte[] PairChanges(byte[] seed, JsonElement changes)
    {
        var result = (byte[])seed.Clone();
        foreach (var pair in changes.EnumerateArray()) result[pair[0].GetInt32()] = pair[1].GetByte();
        return result;
    }
    private static byte[] Changes(byte[] seed, JsonElement changes)
    {
        var result = (byte[])seed.Clone();
        foreach (var change in changes.EnumerateArray()) Hex(change, "hex").CopyTo(result, I(change, "offset"));
        return result;
    }
    private sealed record Inputs(string Rom, string Wram, string Hram, string Vram, string Palette, string? Hardware, string Output)
    {
        internal IEnumerable<string> Paths => new[] { Rom, Wram, Hram, Vram, Palette, Hardware }.Where(path => path is not null).Select(path => path!);
    }
}
