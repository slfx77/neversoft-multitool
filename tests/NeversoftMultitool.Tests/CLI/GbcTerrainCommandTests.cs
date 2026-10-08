using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

public sealed class GbcTerrainCommandTests(TestPaths paths)
{
    [Theory]
    [InlineData(1, 5, 2560)]
    [InlineData(2, 7, 62160)]
    public void FullCatalogExportsEveryOwnedWordAndExactSourceWithoutInventedCollisionClasses(int game, int levelCount,
        int wordCount)
    {
        WithSource(game, (root, input, rom) =>
        {
            var output = Path.Combine(root, "output");
            Assert.Equal(0, GbcTerrainCommand.Execute(input, outputDirectory: output));
            using var json = Manifest(output);
            var manifest = json.RootElement;
            Assert.Equal($"thps{game}-gbc", S(manifest, "titleId"));
            Assert.Equal(Hash(rom), S(manifest, "romSha256"));
            Assert.Equal(JsonValueKind.Null, manifest.GetProperty("selectedLevel").ValueKind);
            var levels = manifest.GetProperty("levels");
            Assert.Equal(Enumerable.Range(0, levelCount), levels.EnumerateArray().Select(value => I(value, "globalLevel")));
            var total = 0;
            foreach (var level in levels.EnumerateArray())
            {
                var index = I(level, "globalLevel");
                var family = S(level, "family");
                var tables = level.GetProperty("wordTables");
                Assert.Equal(game == 1 ? "tileClassification" : index % 2 == 0 ? "heightProfile" : "terrainGrid", family);
                Assert.Equal(family == "terrainGrid" ? 16 : 1, tables.GetArrayLength());
                foreach (var table in tables.EnumerateArray())
                {
                    var source = table.GetProperty("source");
                    var values = table.GetProperty("values").EnumerateArray().Select(value => value.GetUInt16()).ToArray();
                    Assert.Equal(I(table, "width") * I(table, "height"), values.Length);
                    Assert.Equal(values.Length * 2, I(source, "bytes"));
                    var expected = Enumerable.Range(0, values.Length).Select(word =>
                        BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(I(source, "romOffset") + word * 2, 2)));
                    Assert.Equal(expected, values);
                    total += values.Length;
                    if (game == 1)
                    {
                        Assert.Equal(256, I(table, "width"));
                        Assert.Equal(2, I(table, "height"));
                        Assert.Equal(0x1D446 + index * 1024, I(source, "romOffset"));
                        foreach (var (role, offset, bytes) in new[]
                                 {
                                     ("levelProgressionStopsAt4", 0x200A, 11), ("mapSelector213C", 0x213C, 18),
                                     ("selectedMapIndex", 0x220C + index, 1), ("chunkTableSelector", 0x1C5A1 + index * 2, 2)
                                 })
                        {
                            var evidence = level.GetProperty("bindings").EnumerateArray()
                                .Single(value => S(value, "role") == role).GetProperty("source");
                            Assert.Equal(offset, I(evidence, "romOffset"));
                            Assert.Equal(bytes, I(evidence, "bytes"));
                        }
                    }
                    else if (family == "heightProfile")
                    {
                        Assert.Equal(new[] { 2824, 2400, 3480, 4304 }[index / 2], values.Length);
                        Assert.Equal(new[] { 0x24000, 0x25720, 0x2C764, 0x1AC000 }[index / 2], I(source, "romOffset"));
                        var next = level.GetProperty("bindings").EnumerateArray()
                            .Single(value => S(value, "role") == "followingCountedRecord").GetProperty("source");
                        Assert.Equal(I(source, "romOffset") + values.Length * 2, I(next, "romOffset"));
                        Assert.Equal(1 + rom[I(next, "romOffset")] * 4, I(next, "bytes"));
                        foreach (var (role, offset, bytes) in new[]
                                 { ("stageScriptSelector", 0x1E28, 28), ("cameraCommandDispatch", 0x1984, 2) })
                        {
                            var evidence = level.GetProperty("bindings").EnumerateArray()
                                .Single(value => S(value, "role") == role).GetProperty("source");
                            Assert.Equal(offset, I(evidence, "romOffset"));
                            Assert.Equal(bytes, I(evidence, "bytes"));
                        }
                    }
                    else
                    {
                        Assert.Equal(32, I(table, "width"));
                        Assert.Equal(32, I(table, "height"));
                    }
                }
            }
            Assert.Equal(wordCount, total);
            VerifySegments(manifest, rom, game, null);
            VerifySources(output, manifest, rom);
            Assert.Equal(rom, File.ReadAllBytes(input));
        });
    }

    [Theory]
    [InlineData(1, 4, "tileClassification", 512)]
    [InlineData(2, 2, "heightProfile", 2400)]
    [InlineData(2, 3, "terrainGrid", 16384)]
    [InlineData(2, 4, "heightProfile", 3480)]
    public void SelectedCommandExportsOnlyTheRequestedGlobalLevel(int game, int selected, string family, int words)
    {
        WithSource(game, (root, input, rom) =>
        {
            var output = Path.Combine(root, "selected");
            var command = GbcTerrainCommand.Create();
            var parsed = command.Parse([input, "--level", selected.ToString(), "-o", output]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, parsed.InvokeAsync().GetAwaiter().GetResult());
            using var json = Manifest(output);
            var manifest = json.RootElement;
            Assert.Equal(selected, I(manifest, "selectedLevel"));
            var level = Assert.Single(manifest.GetProperty("levels").EnumerateArray());
            Assert.Equal(selected, I(level, "globalLevel"));
            Assert.Equal(family, S(level, "family"));
            Assert.Equal(words, level.GetProperty("wordTables").EnumerateArray()
                .Sum(table => table.GetProperty("values").GetArrayLength()));
            VerifySegments(manifest, rom, game, selected);
            VerifySources(output, manifest, rom);
        });
    }

    [Fact]
    public void InvalidIdentityLevelOrCancellationPublishesNothing()
    {
        WithSource(1, (root, input, rom) =>
        {
            var output = Path.Combine(root, "output");
            foreach (var level in new[] { -1, 5, 7 })
                Assert.Equal(1, GbcTerrainCommand.Execute(input, level, output));
            rom[^1] ^= 1;
            File.WriteAllBytes(input, rom);
            Assert.Equal(1, GbcTerrainCommand.Execute(input, outputDirectory: output));
            Assert.False(Directory.Exists(output));
        });
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            GbcTerrainCommand.Execute("missing.gbc", token: cancellation.Token));
        Assert.NotEmpty(GbcTerrainCommand.Create().Parse([]).Errors);
    }

    [Fact]
    public void CompleteDestinationPreflightPreservesOriginalsAndPublishesNoEarlierSources()
    {
        WithSource(1, (root, input, rom) =>
        {
            var output = Path.Combine(root, "output");
            Directory.CreateDirectory(output);
            var destination = Path.Combine(output, "gbc-terrain-manifest.json");
            // A copied cartridge at the last destination must stop all earlier planned source files.
            File.WriteAllBytes(destination, rom);
            Assert.Equal(1, GbcTerrainCommand.Execute(input, outputDirectory: output));
            Assert.Equal(new[] { destination }, Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(rom, File.ReadAllBytes(destination));
            Assert.Equal(1, GbcTerrainCommand.Execute(input, outputDirectory: input));
            Assert.Equal(rom, File.ReadAllBytes(input));

            var directoryOutput = Path.Combine(root, "blocked");
            Directory.CreateDirectory(Path.Combine(directoryOutput, "gbc-terrain-manifest.json"));
            Assert.Equal(1, GbcTerrainCommand.Execute(input, outputDirectory: directoryOutput));
            Assert.Empty(Directory.GetFiles(directoryOutput, "*", SearchOption.AllDirectories));
        });
    }

    private static void VerifySources(string output, JsonElement manifest, byte[] rom)
    {
        var sources = manifest.GetProperty("sources");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources.EnumerateArray())
        {
            var name = S(source, "path");
            Assert.True(names.Add(name));
            var expected = rom.AsSpan(I(source, "romOffset"), I(source, "bytes")).ToArray();
            Assert.Equal(expected, File.ReadAllBytes(Path.Combine(output, name)));
            Assert.Equal(Hash(expected), S(source, "sha256"));
            var bank = I(source, "bank");
            Assert.Equal(I(source, "romOffset"), bank == 0 ? I(source, "address") : bank * 16384 + I(source, "address") - 0x4000);
        }
        Assert.Equal(names.Count + 1, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
        foreach (var level in manifest.GetProperty("levels").EnumerateArray())
        {
            foreach (var binding in level.GetProperty("bindings").EnumerateArray())
                Assert.Contains(S(binding.GetProperty("source"), "path"), names);
            foreach (var table in level.GetProperty("wordTables").EnumerateArray())
                Assert.Contains(S(table.GetProperty("source"), "path"), names);
        }
        VerifyReferences(manifest);
        return;

        void VerifyReferences(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray()) VerifyReferences(item);
            }
            else if (value.ValueKind == JsonValueKind.Object)
            {
                if (value.TryGetProperty("path", out var path)) Assert.Contains(path.GetString()!, names);
                foreach (var property in value.EnumerateObject()) VerifyReferences(property.Value);
            }
        }
    }

    private static void VerifySegments(JsonElement manifest, byte[] rom, int game, int? selected)
    {
        if (game == 1 || selected is 1 or 3 or 5)
        {
            Assert.False(manifest.TryGetProperty("thps2Segments", out _));
            return;
        }
        var segments = manifest.GetProperty("thps2Segments");
        var levels = segments.GetProperty("levels").EnumerateArray().ToArray();
        Assert.Equal(selected is null ? new[] { 0, 2, 4, 6 } : [selected.Value],
            levels.Select(value => I(value, "globalLevel")));
        var families = segments.GetProperty("families").EnumerateArray().ToDictionary(value => S(value, "name"));
        Assert.Equal(9, families.Count);
        var owners = segments.GetProperty("countedLists").EnumerateArray().ToArray();
        Assert.Equal(selected is null ? 92 : 23, owners.Length);
        Assert.Equal(owners.Length, owners.Select(value => S(value.GetProperty("source"), "path")).Distinct().Count());
        var usedOwners = new HashSet<int>();
        foreach (var level in levels)
        {
            var global = I(level, "globalLevel");
            var selector = global / 2;
            Assert.Equal(selector, I(level, "selector"));
            Assert.Equal(0x18BBB + global * 2, I(level.GetProperty("selection"), "romOffset"));
            var bindings = level.GetProperty("lists").EnumerateArray().ToArray();
            Assert.Equal(25, bindings.Length);
            foreach (var binding in bindings)
            {
                var family = families[S(binding, "family")];
                var pointer = binding.GetProperty("pointer");
                var pointerOffset = I(family.GetProperty("root"), "romOffset") +
                                    (selector * I(family, "slotsPerLevel") + I(binding, "slot")) * 3;
                Assert.Equal(pointerOffset, I(pointer, "romOffset"));
                var ownerIndex = I(binding, "countedListIndex");
                usedOwners.Add(ownerIndex);
                var owner = owners[ownerIndex];
                Assert.Equal(ownerIndex, I(owner, "index"));
                var address = BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(pointerOffset + 1, 2));
                Assert.Equal(rom[pointerOffset], I(owner.GetProperty("source"), "bank"));
                Assert.Equal(address, I(owner.GetProperty("source"), "address"));
            }
            foreach (var (slot, anchor) in new[] { (10, "anchorZero"), (11, "anchorNonzero") })
            {
                var classifier = bindings.Single(value => S(value, "family") == "classifiedIntervals" && I(value, "slot") == slot);
                Assert.Equal(I(bindings.Single(value => S(value, "family") == anchor), "countedListIndex"),
                    I(classifier, "countedListIndex"));
            }
        }
        Assert.Equal(owners.Length, usedOwners.Count);
        foreach (var owner in owners)
        {
            var source = owner.GetProperty("source");
            var offset = I(source, "romOffset");
            var count = rom[offset];
            var stride = I(owner, "recordBytes");
            Assert.Equal(count, I(owner, "count"));
            Assert.Equal(1 + count * stride, I(source, "bytes"));
            Assert.Equal(offset, I(owner.GetProperty("countSource"), "romOffset"));
            Assert.Equal(1, I(owner.GetProperty("countSource"), "bytes"));
            var pairs = owner.GetProperty("pairs");
            var triples = owner.GetProperty("triples");
            Assert.Equal(count, (stride == 4 ? pairs : triples).GetArrayLength());
            Assert.Equal(0, (stride == 4 ? triples : pairs).GetArrayLength());
            foreach (var record in (stride == 4 ? pairs : triples).EnumerateArray())
            {
                var recordOffset = offset + 1 + I(record, "index") * stride;
                Assert.Equal(recordOffset, I(record.GetProperty("source"), "romOffset"));
                Assert.Equal(stride, I(record.GetProperty("source"), "bytes"));
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(recordOffset, 2)), I(record, "firstWord"));
                Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(recordOffset + 2, 2)), I(record, "secondWord"));
                if (stride == 6)
                    Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(recordOffset + 4, 2)), I(record, "thirdWord"));
            }
        }
        var path = segments.GetProperty("indexedPath");
        if (selected is not (null or 4))
        {
            Assert.Equal(JsonValueKind.Null, path.ValueKind);
            return;
        }
        Assert.Equal(4, I(path, "globalLevel"));
        Assert.Equal(2, I(path, "selector"));
        Assert.Equal(543, I(path, "recordCount"));
        Assert.Equal(5, I(path, "recordBytes"));
        Assert.Equal(0x2E3CE, I(path.GetProperty("source"), "romOffset"));
        Assert.Equal(2715, I(path.GetProperty("source"), "bytes"));
        var records = path.GetProperty("records");
        Assert.Equal(543, records.GetArrayLength());
        foreach (var record in records.EnumerateArray())
        {
            var offset = 0x2E3CE + I(record, "index") * 5;
            Assert.Equal(offset, I(record.GetProperty("source"), "romOffset"));
            Assert.Equal(rom[offset], I(record, "selectorByte"));
            Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(offset + 1, 2)), I(record, "firstWord"));
            Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(rom.AsSpan(offset + 3, 2)), I(record, "secondWord"));
        }
    }

    private void WithSource(int game, [JetBrains.Annotations.InstantHandle] Action<string, string, byte[]> action)
    {
        var source = paths.FindGbcRom(game == 1 ? "Tony Hawk's Pro Skater (2000-3, GBC - Final)" : "Tony Hawk's Pro Skater 2 (2000-11, GBC - Final)");
        Assert.SkipWhen(source is null, "GBC cartridge not available");
        var parent = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(paths.SampleBuildsDir!)!)!, "TestOutput");
        var root = Path.Combine(parent, "gbc-terrain-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var input = Path.Combine(root, "source.gbc");
            var rom = File.ReadAllBytes(source);
            File.WriteAllBytes(input, rom);
            action(root, input, rom);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root, parent, "gbc-terrain-test-");
        }
    }

    private static JsonDocument Manifest(string output) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "gbc-terrain-manifest.json")));
    private static string Hash(byte[] value) => Convert.ToHexStringLower(SHA256.HashData(value));
    private static string S(JsonElement value, string name) => value.GetProperty(name).GetString()!;
    private static int I(JsonElement value, string name) => value.GetProperty(name).GetInt32();
}
