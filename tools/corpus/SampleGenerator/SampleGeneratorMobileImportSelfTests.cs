using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace SampleGenerator;

internal static class SampleGeneratorMobileImportSelfTests
{
    internal static int Run()
    {
        const string prefix = "SampleGenerator_MobileImport_";
        var root = Directory.CreateTempSubdirectory(prefix).FullName;
        try
        {
            var source = Directory.CreateDirectory(Path.Combine(root, "Source")).FullName;
            var research = Path.Combine(root, "Research");
            var samples = Path.Combine(root, "Samples");
            var original = Package("a.jar", "Tony Hawk's Underground", "THUG.Main", "game.bin");
            File.Copy(original, Path.Combine(source, "duplicate.jar"));
            Package("repack.jar", "Tony Hawks Underground", "THUG.Main", "game.bin");
            Package("unsafe.jar", "Tony Hawks Underground", "THUG.Main", "../escape.bin");
            Package("vert.jar", "Tony Hawk VERT", "thawk11", "game.bin");
            Package("meboy.jar", "Tony Hawk 2", "MeBoy", "TONYHAWK'S2BTGE0");
            var before = Directory.GetFiles(source).ToDictionary(Path.GetFileName, Hash);
            SampleGeneratorConfig.Configure(source, research, samples);
            Assert(SampleGeneratorMobileOperations.Run(null) == 0, "import completes with quarantined package");
            using (var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(samples, "mobile-catalog.json"))))
            {
                var catalog = document.RootElement;
                var variants = catalog.GetProperty("variants").EnumerateArray().ToArray();
                Assert(catalog.GetProperty("duplicateCopies").GetInt32() == 1, "exact duplicates counted");
                Assert(variants.Count(v => v.GetProperty("status").GetString() == "imported") == 2,
                    "different manifests preserve distinct packages");
                Assert(variants.Count(v => v.GetProperty("status").GetString() == "out-of-scope") == 2,
                    "VERT and MeBoy excluded");
                var imported = variants.Where(v => v.GetProperty("status").GetString() == "imported").ToArray();
                Assert(imported.Select(v => v.GetProperty("payloadSha256").GetString()).Distinct().Count() == 1,
                    "repacked payload relationship retained");
                Assert(imported.Any(v => v.GetProperty("sources").GetArrayLength() == 2), "duplicate provenance retained");
                var quarantined = variants.Single(v => v.GetProperty("status").GetString() == "quarantined");
                var quarantinePath = Path.Combine(samples, quarantined.GetProperty("outputPath").GetString()!);
                Assert(File.Exists(Path.Combine(quarantinePath, "original.jar")) &&
                       !Directory.Exists(Path.Combine(quarantinePath, "Contents")), "unsafe package preserved without extraction");
            }
            Assert(Directory.GetDirectories(samples).Length == 1, "excluded titles create no build directories");
            Assert(before.All(pair => Hash(Path.Combine(source, pair.Key!)) == pair.Value), "sources remain unchanged");
            Assert(SampleGeneratorMobileOperations.Run("Underground") == 0, "regeneration succeeds");
            Assert(!File.Exists(Path.Combine(root, "escape.bin")), "no traversal output");
            Console.WriteLine("SampleGenerator mobile import self-test passed (11 checks).");
            return 0;

            string Package(string file, string name, string entryClass, string resource)
            {
                var path = Path.Combine(source, file);
                using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
                using (var manifest = new StreamWriter(archive.CreateEntry("META-INF/MANIFEST.MF").Open()))
                    manifest.Write($"Manifest-Version: 1.0\r\nMIDlet-Name: {name}\r\nMIDlet-1: {name},icon.png,{entryClass}\r\n");
                using (var payload = new StreamWriter(archive.CreateEntry(resource).Open()))
                    payload.Write("synthetic game bytes");
                return path;
            }
        }
        finally
        {
            if (!SampleGeneratorPathSafety.IsStrictDescendant(root, Path.GetTempPath()) ||
                !Path.GetFileName(root).StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected mobile import self-test cleanup path.");
            SampleGeneratorPathSafety.RejectReparseTraversal(root, root);
            Directory.Delete(root, recursive: true);
        }
    }

    private static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static void Assert(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException($"Mobile import self-test failed: {description}.");
    }
}
