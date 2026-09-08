using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PgBodyCommandTests(TestPaths paths)
{
    [CorpusFact]
    public void RepackedKnownClassesExportVersionedTypedDataExactSourcesAndPngsAndAllowRepeatOutput()
    {
        WithJar((input, output, resources, _) =>
        {
            var original = File.ReadAllBytes(input);
            Assert.Equal(0, PgBodyCommand.Execute(input, output));
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "body.json")));
            Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
            var data = json.RootElement.GetProperty("data");
            Assert.Equal(2, data.GetProperty("poses").GetArrayLength());
            Assert.Equal(-257, data.GetProperty("clips")[0].GetProperty("speedCoefficient").GetInt32());
            Assert.True(data.GetProperty("clips")[0].GetProperty("nonmonotonic").GetBoolean());
            Assert.Equal(13, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            foreach (var resource in resources)
                Assert.Equal(resource.Value,
                    File.ReadAllBytes(Path.Combine(output, "resources", $"resource_{resource.Key:D3}.bin")));
            foreach (var png in Directory.GetFiles(output, "*.png", SearchOption.AllDirectories))
                Assert.True(File.ReadAllBytes(png).AsSpan(0, 8)
                    .SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
            Assert.Equal(0, PgBodyCommand.Execute(input, output));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [CorpusFact]
    public void FinalManifestMatchingAdjacentOriginalPreflightsBeforeAnyResourceOrImageWrite()
    {
        WithJar((input, output, _, _) =>
        {
            var adjacent = Path.Combine(Path.GetDirectoryName(input)!, "original-pixels.bin");
            byte[] bytes = [0x13, 0x37, 0, 255, 129];
            File.WriteAllBytes(adjacent, bytes);
            Assert.Equal(0, PgBodyCommand.Execute(input, output + "-control"));
            Directory.CreateDirectory(output);
            var manifest = Path.Combine(output, "body.json");
            File.Copy(adjacent, manifest);
            var image = Path.Combine(output, "images", "part_00", "variant_00", "atlas.png");
            Directory.CreateDirectory(Path.GetDirectoryName(image)!);
            byte[] priorImage = [8, 6, 7, 5, 3, 0, 9];
            File.WriteAllBytes(image, priorImage);
            var original = File.ReadAllBytes(input);
            Assert.Equal(1, PgBodyCommand.Execute(input, output));
            Assert.Equal(2, Directory.GetFiles(output, "*", SearchOption.AllDirectories).Length);
            Assert.Equal(bytes, File.ReadAllBytes(manifest));
            Assert.Equal(bytes, File.ReadAllBytes(adjacent));
            Assert.Equal(priorImage, File.ReadAllBytes(image));
            Assert.Equal(original, File.ReadAllBytes(input));
        });
    }

    [CorpusFact]
    public void MalformedAtlasMissingChangedClassesAndCancellationDoNotCreateOutput()
    {
        WithJar((input, output, resources, classes) =>
        {
            Assert.Equal(0, PgBodyCommand.Execute(input, output + "-control"));
            var directory = Path.GetDirectoryName(input)!;
            var malformedResources = resources.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
            malformedResources[102] = malformedResources[102][..^1];
            var malformed = WriteJar(Path.Combine(directory, "malformed.jar"), malformedResources, classes);
            Assert.Contains("Truncated", Assert.Throws<InvalidDataException>(() => PgBodyFile.Read(malformed)).Message);
            Assert.Equal(1, PgBodyCommand.Execute(malformed, output));
            Assert.False(Directory.Exists(output));
            var missingClasses = classes.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
            missingClasses.Remove("p.class");
            var missing = WriteJar(Path.Combine(directory, "missing.jar"), resources, missingClasses);
            Assert.Contains("class profile",
                Assert.Throws<InvalidDataException>(() => PgBodyFile.Read(missing)).Message);
            Assert.Equal(1, PgBodyCommand.Execute(missing, output));
            Assert.False(Directory.Exists(output));
            var changedClasses = classes.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray());
            changedClasses["p.class"][^1] ^= 1;
            var changed = WriteJar(Path.Combine(directory, "changed.jar"), resources, changedClasses);
            Assert.Contains("class profile",
                Assert.Throws<InvalidDataException>(() => PgBodyFile.Read(changed)).Message);
            Assert.Equal(1, PgBodyCommand.Execute(changed, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, PgBodyCommand.Execute(input, output, new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    [CorpusFact]
    public void DuplicateAndOversizedResourcesFailAtTheIntendedGuard()
    {
        WithJar((input, output, resources, classes) =>
        {
            Assert.Equal(2, PgBodyFile.Read(input).Data.Poses.Count);
            var duplicate = WriteJar(Path.Combine(Path.GetDirectoryName(input)!, "duplicate.jar"), resources, classes,
                Bundle(new Dictionary<int, byte[]> { [95] = resources[95] }));
            Assert.Contains("duplicated",
                Assert.Throws<InvalidDataException>(() => PgBodyFile.Read(duplicate)).Message);
            Assert.Equal(1, PgBodyCommand.Execute(duplicate, output));
            Assert.False(Directory.Exists(output));
            var huge = resources.ToDictionary(pair => pair.Key, pair => pair.Value);
            huge[102] = new byte[2 * 1024 * 1024 + 1];
            var oversized = WriteJar(Path.Combine(Path.GetDirectoryName(input)!, "oversized.jar"), huge, classes);
            Assert.Contains("byte budget",
                Assert.Throws<InvalidDataException>(() => PgBodyFile.Read(oversized)).Message);
            Assert.Equal(1, PgBodyCommand.Execute(oversized, output));
            Assert.False(Directory.Exists(output));
        });
    }

    private void WithJar(Action<string, string, Dictionary<int, byte[]>, Dictionary<string, byte[]>> action)
    {
        var original = Path.Combine(paths.SampleBuildsDir ?? "", "Tony Hawk's Proving Ground (J2ME - Variants)",
            "Variants",
            "06fc12bbf51d9e2e53de2811ead2799ab3bfba98ca62d083dd725852fc50328e", "original.jar");
        Assert.SkipUnless(File.Exists(original), "PG original class corpus required.");
        var classes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using (var jar = ZipFile.OpenRead(original))
            foreach (var entry in jar.Entries.Where(entry =>
                         entry.FullName.EndsWith(".class", StringComparison.Ordinal)))
            {
                using var stream = entry.Open();
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                classes.Add(entry.FullName, buffer.ToArray());
            }

        var directory = Path.Combine(Path.GetTempPath(), "pg-body-command-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var resources = PgBodyFileTests.Fixture();
            var input = WriteJar(Path.Combine(directory, "original.jar"), resources, classes);
            Assert.Equal(2, PgBodyFile.Read(input).Data.Poses.Count);
            action(input, Path.Combine(directory, "output"), resources, classes);
        }
        finally
        {
            var full = Path.GetFullPath(directory);
            if (Path.GetDirectoryName(full) !=
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath())) ||
                !Path.GetFileName(full).StartsWith("pg-body-command-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected PG body test directory.");
            Directory.Delete(full, true);
        }
    }

    private static string WriteJar(string path, Dictionary<int, byte[]> resources, Dictionary<string, byte[]> classes,
        byte[]? duplicate = null)
    {
        using var jar = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var stream = jar.CreateEntry("META-INF/MANIFEST.MF").Open())
        using (var writer = new StreamWriter(stream))
            writer.Write("Manifest-Version: 1.0\r\nMIDlet-Name: Tony Hawk\r\nMIDlet-1: Tony Hawk,,p\r\n\r\n");
        foreach (var item in classes)
        {
            using var stream = jar.CreateEntry(item.Key).Open();
            stream.Write(item.Value);
        }

        using (var stream = jar.CreateEntry("res.raw").Open()) stream.Write(Bundle(resources));
        if (duplicate != null)
        {
            using var stream = jar.CreateEntry("res2.raw").Open();
            stream.Write(duplicate);
        }

        return path;
    }

    private static byte[] Bundle(Dictionary<int, byte[]> resources)
    {
        var header = 5 + resources.Count * 10;
        var raw = new byte[header + resources.Values.Sum(value => value.Length)];
        BinaryPrimitives.WriteUInt32BigEndian(raw, (uint)(raw.Length - 4));
        raw[4] = (byte)resources.Count;
        var index = 0;
        var position = 0;
        foreach (var item in resources.OrderBy(item => item.Key))
        {
            var offset = 5 + index++ * 10;
            raw[offset] = (byte)item.Key;
            BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(offset + 2), (uint)position);
            BinaryPrimitives.WriteUInt32BigEndian(raw.AsSpan(offset + 6), (uint)item.Value.Length);
            item.Value.CopyTo(raw, header + position);
            position += item.Value.Length;
        }

        return raw;
    }
}