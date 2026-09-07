using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Gbc;

namespace SampleGenerator;

internal static class SampleGeneratorGbcSelfTests
{
    internal static int Run()
    {
        var parent = Path.GetFullPath("TestOutput");
        var root = Path.Combine(parent, "gbc-import-self-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var checks = 0;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(root, "Source")).FullName;
            var research = Path.Combine(root, "Research"); var samples = Path.Combine(root, "Samples");
            var rom = Fixture(); var header = GbcCartridgeHeader.Read(rom);
            Check(header.Title == "TONYHAWK'SP" && header.ManufacturerCode == "BTFE" && header.RomBanks == 2 && header.RamBytes == 0, "cartridge metadata");
            var original = Package("source.zip", "original.gbc", rom);
            var copy = Path.Combine(source, "copy.zip"); File.Copy(original, copy);
            var repack = Package("repack.zip", "renamed.gbc", rom);
            var otherRom = rom.ToArray(); otherRom[^1] = 42; Checksums(otherRom); var variant = Package("variant.zip", "variant.gbc", otherRom);
            string[] inputs = [original, copy, repack, variant]; var originalHashes = inputs.ToDictionary(path => path, HashFile);
            SampleGeneratorConfig.Configure(source, research, samples);
            Check(SampleGeneratorGbcOperations.Run(inputs, null) == 0, "valid import");
            using (var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(samples, "gbc-catalog.json"))))
            {
                var catalog = json.RootElement; var variants = catalog.GetProperty("variants").EnumerateArray().ToArray();
                Check(catalog.GetProperty("sourceFiles").GetInt32() == 4 && catalog.GetProperty("uniquePackages").GetInt32() == 3
                    && catalog.GetProperty("duplicatePackages").GetInt32() == 1 && variants.Length == 2, "ZIP and ROM dedup are separate");
                var first = variants.Single(row => row.GetProperty("romSha256").GetString() == Hash(rom));
                Check(first.GetProperty("packages").GetArrayLength() == 2 && first.GetProperty("packages").EnumerateArray().Sum(row => row.GetProperty("sources").GetArrayLength()) == 3, "all repack/duplicate provenance");
                Check(File.ReadAllBytes(Path.Combine(samples, first.GetProperty("romPath").GetString()!)).SequenceEqual(rom), "verbatim canonical ROM");
                foreach (var row in variants)
                    foreach (var package in row.GetProperty("packages").EnumerateArray())
                    {
                        var stored = Path.Combine(samples, row.GetProperty("outputPath").GetString()!, "Sources", package.GetProperty("sha256").GetString()!, "original.zip");
                        Check(HashFile(stored) == package.GetProperty("sha256").GetString(), "original archive preservation");
                    }
            }
            var before = Inventory(samples);
            Check(SampleGeneratorGbcOperations.Run(inputs, null) == 0 && Same(before, Inventory(samples)), "idempotent import");
            Check(SampleGeneratorGbcOperations.Run([copy], null) == 0 && Same(before, Inventory(samples)), "partial rerun retains all variants and provenance");
            var laterCopy = Path.Combine(source, "later-copy.zip"); File.Copy(original, laterCopy);
            Check(SampleGeneratorGbcOperations.Run([laterCopy], null) == 0, "incremental duplicate alias import");
            using (var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(samples, "gbc-catalog.json"))))
                Check(json.RootElement.GetProperty("sourceFiles").GetInt32() == 5 && json.RootElement.GetProperty("uniqueRoms").GetInt32() == 2,
                    "incremental alias preserves prior ROMs and source paths");
            before = Inventory(samples);
            var researchBefore = Inventory(research);
            var cacheRelative = $"Tony Hawk's Pro Skater (GBC - Variants)/Variants/{Hash(otherRom)}/Sources/{HashFile(variant)}/original.zip";
            File.Delete(Path.Combine(research, cacheRelative));
            Check(SampleGeneratorGbcOperations.Run([copy], null) == 0 && Same(researchBefore, Inventory(research))
                && Same(before, Inventory(samples)), "missing first-root cache restored from verified second root");
            var catalogPath = Path.Combine(samples, "gbc-catalog.json");
            var catalogBytes = File.ReadAllBytes(catalogPath);
            foreach (var malformed in new[] { "variant", "package", "merged-alias-bound" })
            {
                var node = JsonNode.Parse(catalogBytes)!;
                if (malformed == "variant") node["variants"]![0] = null;
                else if (malformed == "package") node["variants"]![0]!["packages"]![0] = null;
                else node["variants"]![0]!["packages"]![0]!["sources"] = new JsonArray(
                    Enumerable.Range(0, 1024).Select(index => JsonValue.Create(Path.Combine(source, $"historical-{index}.zip")) as JsonNode).ToArray());
                File.WriteAllText(catalogPath, node.ToJsonString());
                var malformedBefore = Inventory(samples);
                Reject(() => SampleGeneratorGbcOperations.Run([copy], null), "malformed existing catalog: " + malformed);
                Check(Same(malformedBefore, Inventory(samples)) && Same(researchBefore, Inventory(research)),
                    "malformed existing catalog publishes nothing: " + malformed);
                File.WriteAllBytes(catalogPath, catalogBytes);
            }
            var excessRepacks = Enumerable.Range(0, 32).Select(index => Package($"repack-limit-{index}.zip", $"repack-{index}.gbc", rom)).ToArray();
            Reject(() => SampleGeneratorGbcOperations.Run(excessRepacks, null), "merged variant package bound");
            Check(Same(before, Inventory(samples)) && Same(researchBefore, Inventory(research)), "merged package bound publishes nothing");
            var broken = rom.ToArray(); broken[0x150] ^= 1;
            var invalid = Package("late-invalid.zip", "broken.gbc", broken);
            Reject(() => SampleGeneratorGbcOperations.Run([.. inputs, invalid], null), "late invalid global checksum");
            Check(Same(before, Inventory(samples)), "late invalid archive publishes nothing");
            var unsafeArchive = Package("unsafe.zip", "../escape.gbc", rom);
            Reject(() => SampleGeneratorGbcOperations.Run([unsafeArchive], null), "unsafe ZIP member path");
            Check(!File.Exists(Path.Combine(root, "escape.gbc")), "unsafe member cannot escape");
            foreach (var at in new[] { 0x104, 0x14D, 0x14F })
            {
                var corrupted = rom.ToArray(); corrupted[at] ^= 1;
                Reject(() => GbcCartridgeHeader.Read(corrupted), "independent logo/header/global gate");
            }
            var wrongSize = rom[..^1]; Reject(() => GbcCartridgeHeader.Read(wrongSize), "declared ROM extent");
            // Conflicting late catalog destination is a directory. The research root is empty;
            // its earlier raw outputs must not be written before sample-root preflight completes.
            var research2 = Path.Combine(root, "Research2"); var sample2 = Path.Combine(root, "Samples2");
            SampleGeneratorConfig.Configure(source, research2, sample2);
            Directory.CreateDirectory(Path.Combine(sample2, "gbc-catalog.json"));
            Reject(() => SampleGeneratorGbcOperations.Run(inputs, null), "late destination conflict");
            Check(!Directory.EnumerateFiles(research2, "*", SearchOption.AllDirectories).Any(), "both roots preflight before publication");
            Check(originalHashes.All(pair => HashFile(pair.Key) == pair.Value), "original sources unchanged");
            Console.WriteLine($"SampleGenerator GBC self-test passed ({checks} checks)."); return 0;

            void Check(bool condition, string name)
            {
                if (!condition) throw new InvalidOperationException("GBC self-test failed: " + name);
                checks++;
            }
            void Reject(Action action, string name)
            {
                try { action(); }
                catch (Exception ex) when (ex is InvalidDataException or ArgumentException or InvalidOperationException)
                { checks++; return; }
                throw new InvalidOperationException("GBC self-test unexpectedly accepted: " + name);
            }
            string Package(string name, string member, byte[] bytes)
            {
                var path = Path.Combine(source, name); using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                using var stream = archive.CreateEntry(member).Open(); stream.Write(bytes); return path;
            }
        }
        finally
        {
            var full = Path.GetFullPath(root);
            if (!SampleGeneratorPathSafety.IsStrictDescendant(full, parent) || !Path.GetFileName(full).StartsWith("gbc-import-self-test-", StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected GBC self-test cleanup directory");
            SampleGeneratorPathSafety.RejectReparseTraversal(parent, full); Directory.Delete(full, true);
        }
    }

    private static byte[] Fixture()
    {
        var bytes = new byte[32768];
        Convert.FromHexString("CEED6666CC0D000B03730083000C000D0008111F8889000EDCCC6EE6DDDDD999BBBB67636E0EECCCDDDC999FBBB9333E").CopyTo(bytes, 0x104);
        Encoding.ASCII.GetBytes("TONYHAWK'SPBTFE").CopyTo(bytes, 0x134);
        bytes[0x143] = 0xC0; bytes[0x144] = (byte)'5'; bytes[0x145] = (byte)'2'; bytes[0x147] = 0x19; bytes[0x14A] = 1; bytes[0x14B] = 0x33;
        Checksums(bytes); return bytes;
    }
    private static void Checksums(byte[] bytes)
    {
        bytes[0x14D] = 0;
        for (var i = 0x134; i <= 0x14C; i++) bytes[0x14D] = unchecked((byte)(bytes[0x14D] - bytes[i] - 1));
        var sum = bytes.Where((_, index) => index is not (0x14E or 0x14F)).Sum(value => (int)value);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(0x14E), (ushort)sum);
    }
    private static Dictionary<string, string> Inventory(string root) => Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => Path.GetRelativePath(root, path), HashFile);
    private static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.All(pair => b.GetValueOrDefault(pair.Key) == pair.Value);
    private static string HashFile(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
