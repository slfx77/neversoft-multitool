using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace SampleGenerator;

internal static class SampleGeneratorMobileSelfTests
{
    internal static int Run()
    {
        const string prefix = "SampleGenerator_Mobile_";
        var root = Directory.CreateTempSubdirectory(prefix).FullName;
        var checks = 0;
        try
        {
            var manifestPath = CreateArchive(root, "manifest.jar", CompressionLevel.Optimal,
                ("META-INF/MANIFEST.MF", "Manifest-Version: 1.0\r\nMIDlet-Name: Tony Hawk's\r\n  Underground\r\nMIDlet-Vendor: Glu\r\n\r\nName: game.class\r\nMIDlet-Vendor: Ignored\r\n"));
            using (var archive = ZipFile.OpenRead(manifestPath))
            {
                var manifest = SampleGeneratorMobileArchive.ReadManifest(archive);
                Check(manifest["midlet-name"] == "Tony Hawk's Underground", "folded, case-insensitive manifest");
                Check(manifest["MIDlet-Vendor"] == "Glu" && !manifest.ContainsKey("Name"),
                    "manifest main section only");
            }

            var plainPath = CreateArchive(root, "plain.jar", CompressionLevel.Optimal, ("game.bin", "game bytes"));
            using (var archive = ZipFile.OpenRead(plainPath))
                Check(SampleGeneratorMobileArchive.ReadManifest(archive).Count == 0, "missing manifest");

            foreach (var invalid in new[]
                     {
                         "../escape.bin", "../", "folder/../../escape.bin", "/absolute.bin", "C:/absolute.bin",
                         "folder\\..\\escape.bin", "folder/file.bin:stream", "folder/file.", "folder/file ",
                         "folder/NUL.txt", "folder/question?.bin", "folder//file.bin"
                     })
            {
                var number = checks;
                var path = CreateArchive(root, $"invalid-{number}.zip", CompressionLevel.NoCompression,
                    ("safe.bin", "safe"), (invalid, invalid.EndsWith('/') ? "" : "unsafe"));
                var destination = Path.Combine(root, $"invalid-output-{number}");
                ExpectRejected(() => SampleGeneratorMobileArchive.Extract(path, destination),
                    $"unsafe archive path {invalid}");
                Check(!Directory.Exists(destination), $"preflight writes nothing for {invalid}");
            }

            foreach (var pair in new[]
                     {
                         ("game.bin", "GAME.BIN"), ("folder/game.bin", "folder\\game.bin"),
                         ("folder", "folder/game.bin"), ("folder/game.bin", "FOLDER")
                     })
            {
                var number = checks;
                var path = CreateArchive(root, $"collision-{number}.zip", CompressionLevel.NoCompression,
                    (pair.Item1, "first"), (pair.Item2, "second"));
                var destination = Path.Combine(root, $"collision-output-{number}");
                ExpectRejected(() => SampleGeneratorMobileArchive.Extract(path, destination),
                    $"duplicate or conflicting path {pair}");
                Check(!Directory.Exists(destination), "collision preflight writes nothing");
            }

            var normalPath = CreateArchive(root, "normal.jar", CompressionLevel.Optimal,
                ("folder/", ""), ("folder\\game.bin", "game bytes"), ("root.bin", "root bytes"));
            var normalDestination = Path.Combine(root, "normal-output");
            SampleGeneratorMobileArchive.Extract(normalPath, normalDestination);
            Check(File.ReadAllText(Path.Combine(normalDestination, "folder", "game.bin")) == "game bytes" &&
                  File.ReadAllText(Path.Combine(normalDestination, "root.bin")) == "root bytes",
                "extraction preserves directory paths and normalizes backslashes");
            ExpectRejected(() => SampleGeneratorMobileArchive.Extract(normalPath, normalDestination),
                "existing output files are not overwritten");
            Check(File.ReadAllText(Path.Combine(normalDestination, "root.bin")) == "root bytes",
                "existing output remains intact");

            var first = CreateArchive(root, "first.jar", CompressionLevel.NoCompression,
                ("META-INF/MANIFEST.MF", "MIDlet-Name: First\r\n"), ("game.bin", "game bytes"),
                ("folder/data.bin", "other bytes"));
            var repack = CreateArchive(root, "repack.jar", CompressionLevel.SmallestSize,
                ("folder/", ""), ("folder/data.bin", "other bytes"), ("game.bin", "game bytes"),
                ("META-INF/MANIFEST.MF", "MIDlet-Name: Changed\r\n"), ("META-INF/EXTRA.SF", "signature"));
            var edited = CreateArchive(root, "edited.jar", CompressionLevel.Optimal,
                ("game.bin", "edited game bytes"), ("folder/data.bin", "other bytes"));
            var renamed = CreateArchive(root, "renamed.jar", CompressionLevel.Optimal,
                ("Game.bin", "game bytes"), ("folder/data.bin", "other bytes"));
            Check(GetPayloadHash(first) == GetPayloadHash(repack),
                "payload hash ignores ZIP order, recompression, directories, and META-INF changes");
            Check(GetPayloadHash(first) != GetPayloadHash(edited), "payload hash detects game byte changes");
            Check(GetPayloadHash(first) != GetPayloadHash(renamed), "payload hash includes exact member names");

            var corrupt = CreateArchive(root, "corrupt.jar", CompressionLevel.NoCompression,
                ("safe.bin", "safe bytes"), ("game.bin", "game bytes"));
            CorruptCentralCrc(corrupt, "game.bin");
            ExpectRejected(() => GetPayloadHash(corrupt), "payload CRC failure");
            var corruptDestination = Path.Combine(root, "corrupt-output");
            ExpectRejected(() => SampleGeneratorMobileArchive.Extract(corrupt, corruptDestination),
                "corrupt extraction");
            Check(!Directory.Exists(corruptDestination), "CRC preflight writes nothing");

            var corruptMetadata = CreateArchive(root, "corrupt-metadata.jar", CompressionLevel.NoCompression,
                ("game.bin", "game bytes"), ("META-INF/MANIFEST.MF", "MIDlet-Name: Game\r\n"));
            CorruptCentralCrc(corruptMetadata, "META-INF/MANIFEST.MF");
            ExpectRejected(() => GetPayloadHash(corruptMetadata), "excluded metadata CRC failure");

            var largeManifest = CreateArchive(root, "large-manifest.jar", CompressionLevel.Optimal,
                ("META-INF/MANIFEST.MF", new string('x', 1024 * 1024 + 1)));
            using (var archive = ZipFile.OpenRead(largeManifest))
                ExpectRejected(() => SampleGeneratorMobileArchive.ReadManifest(archive), "manifest expansion limit");

            Console.WriteLine($"SampleGenerator mobile archive self-test passed ({checks} checks).");
            return 0;
        }
        finally
        {
            var cleanupRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            if (!SampleGeneratorPathSafety.IsStrictDescendant(cleanupRoot, Path.GetTempPath()) ||
                !Path.GetFileName(cleanupRoot).StartsWith(prefix, StringComparison.Ordinal))
                throw new InvalidOperationException($"Refusing mobile self-test cleanup outside its temporary root: {root}");
            SampleGeneratorPathSafety.RejectReparseTraversal(cleanupRoot, cleanupRoot);
            Directory.Delete(cleanupRoot, recursive: true);
        }

        void Check(bool condition, string description)
        {
            if (!condition)
                throw new InvalidOperationException($"Mobile archive self-test failed: {description}.");
            checks++;
        }

        void ExpectRejected(Action action, string description)
        {
            try
            {
                action();
            }
            catch (InvalidDataException)
            {
                checks++;
                return;
            }

            throw new InvalidOperationException($"Mobile archive self-test failed: {description} was accepted.");
        }
    }

    private static string CreateArchive(string root, string name, CompressionLevel compression,
        params (string Name, string Contents)[] entries)
    {
        var path = SampleGeneratorPathSafety.ResolveDestinationPath(root, name);
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entryName, contents) in entries)
        {
            var entry = archive.CreateEntry(entryName, compression);
            using var stream = entry.Open();
            stream.Write(Encoding.UTF8.GetBytes(contents));
        }

        return path;
    }

    private static string GetPayloadHash(string path)
    {
        using var archive = ZipFile.OpenRead(path);
        return SampleGeneratorMobileArchive.PayloadHash(archive);
    }

    private static void CorruptCentralCrc(string path, string entryName)
    {
        var bytes = File.ReadAllBytes(path);
        for (var offset = 0; offset <= bytes.Length - 46; offset++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)) != 0x02014B50)
                continue;
            var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset + 28));
            if (offset + 46 + nameLength > bytes.Length ||
                Encoding.UTF8.GetString(bytes, offset + 46, nameLength) != entryName)
                continue;
            bytes[offset + 16] ^= 0xFF;
            File.WriteAllBytes(path, bytes);
            return;
        }

        throw new InvalidOperationException($"Self-test entry missing from ZIP central directory: {entryName}");
    }
}
