using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

public sealed class MobileArchiveCorpusTests(TestPaths paths)
{
    [Fact]
    public void ImportedJars_EveryMemberMatchesPreservedContents()
    {
        var packages = Imported("J2ME");
        Assert.SkipWhen(packages.Length == 0, "Imported mobile JAR corpus unavailable.");
        foreach (var directory in packages)
        {
            using var archive = ArchiveFileSystem.TryOpen(MobileCorpus.PackageIn(directory));
            Assert.NotNull(archive);
            Assert.Equal(ArchiveAssetType.Jar, archive.Type);
            foreach (var entry in archive.Entries)
            {
                var expectedPath = Path.Combine(directory, "Contents", entry.FullName);
                Assert.True(File.Exists(expectedPath), expectedPath);
                Assert.Equal(File.ReadAllBytes(expectedPath), archive.ReadEntry(entry));
            }
        }

    }

    [Fact]
    public void Project8AndProvingGround_AllNestedBundlesReadWithExactNamesAndBytes()
    {
        var packages = Imported("J2ME");
        Assert.SkipWhen(packages.Length == 0, "Imported mobile JAR corpus unavailable.");
        var bundleCount = 0;
        var memberCount = 0;
        var pngCount = 0;
        var midiCount = 0;
        var otaCount = 0;
        foreach (var directory in packages)
        {
            using var jar = ArchiveFileSystem.TryOpen(MobileCorpus.PackageIn(directory));
            Assert.NotNull(jar);
            foreach (var entry in jar.Entries.Where(entry => entry.Name.EndsWith(".raw", StringComparison.Ordinal)))
            {
                var data = jar.ReadEntry(entry);
                using var nested = jar.TryOpenNested(entry, TestContext.Current.CancellationToken);
                if (entry.Name == "table.raw")
                {
                    Assert.Null(nested);
                    continue;
                }

                Assert.NotNull(nested);
                Assert.Equal(ArchiveAssetType.J2meResource, nested.Type);
                bundleCount++;
                foreach (var member in nested.Entries)
                {
                    var bytes = nested.ReadEntry(member);
                    Assert.Equal(data.AsSpan((int)member.Offset, (int)member.Size).ToArray(), bytes);
                    memberCount++;
                    if (member.Name.EndsWith(".png", StringComparison.Ordinal))
                    {
                        pngCount++;
                    }

                    if (member.Name.EndsWith(".mid", StringComparison.Ordinal))
                    {
                        midiCount++;
                    }

                    if (member.Name.EndsWith(".ott", StringComparison.Ordinal))
                    {
                        otaCount++;
                    }
                }
            }
        }

        // Every kind was met and read; how many there are is the corpus's business, not this reader's.
        Assert.True(bundleCount > 0 && memberCount > 0 && pngCount > 0 && midiCount > 0 && otaCount > 0);
    }

    [Fact]
    public void Zodiac_AllFilesReadThroughSharedFilesystem()
    {
        var directories = Imported("Zodiac");
        Assert.SkipWhen(directories.Length == 0, "Imported Zodiac corpus unavailable.");
        var archivePath = Directory.GetFiles(directories[0], "THSL.dat", SearchOption.AllDirectories).Single();
        using var archive = ArchiveFileSystem.TryOpen(archivePath);
        Assert.NotNull(archive);
        Assert.Equal(ArchiveAssetType.Zodiac, archive.Type);
        Assert.Equal(33, archive.Entries.Count);
        var data = File.ReadAllBytes(archivePath);
        foreach (var entry in archive.Entries)
        {
            Assert.Equal(data.AsSpan((int)entry.Offset, (int)entry.Size).ToArray(), archive.ReadEntry(entry));
        }

        Assert.Equal(FormatProbe.FormatSupport.Supported, FormatProbe.ProbeArchive(archivePath).Support);
    }

    [Fact]
    public void Ngage_AllDecodedFilesMatchIndependentAggregateHash()
    {
        var directories = Imported("N-Gage");
        Assert.SkipWhen(directories.Length == 0, "Imported N-Gage corpus unavailable.");
        var path = Directory.GetFiles(directories[0], "game_data.dz", SearchOption.AllDirectories).Single();
        using var archive = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(archive);
        Assert.Equal(ArchiveAssetType.Dtrz, archive.Type);
        Assert.Equal(428, archive.Entries.Count);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long length = 0;
        foreach (var entry in archive.Entries)
        {
            var bytes = archive.ReadEntry(entry);
            length += bytes.Length;
            digest.AppendData(bytes);
        }

        Assert.Equal(16765652, length);
        Assert.Equal("0fe3399a2e0da7cfa82684a90f3ca3e9471fbb54212e610f5b0b7a3cd96689eb",
            Convert.ToHexStringLower(digest.GetHashAndReset()));
    }

    [Theory]
    [InlineData("crc")]
    [InlineData("method")]
    public void DamagedJars_CannotBeFullyReadThroughSharedBackend(string damage)
    {
        // Synthetic damage of the two kinds met in real downloads: a member whose bytes no longer match
        // its CRC-32, and a member that claims a compression method the backend does not implement.
        var directory = Directory.CreateTempSubdirectory("nmt-damaged-jar-").FullName;
        try
        {
            var path = Path.Combine(directory, damage + ".jar");
            File.WriteAllBytes(path, DamagedJar(damage));
            using var archive = ArchiveFileSystem.TryOpen(path);
            Assert.NotNull(archive);
            Assert.Throws<InvalidDataException>(() =>
            {
                foreach (var entry in archive.Entries)
                {
                    _ = archive.ReadEntry(entry);
                }
            });
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }

    private static byte[] DamagedJar(string damage)
    {
        using var buffer = new MemoryStream();
        using (var zip = new System.IO.Compression.ZipArchive(buffer, System.IO.Compression.ZipArchiveMode.Create, true))
        {
            using (var manifest = zip.CreateEntry("META-INF/MANIFEST.MF", System.IO.Compression.CompressionLevel.NoCompression).Open())
            {
                manifest.Write("Manifest-Version: 1.0\r\n"u8);
            }

            var entry = zip.CreateEntry("game.9", System.IO.Compression.CompressionLevel.NoCompression);
            using var stream = entry.Open();
            stream.Write(Enumerable.Range(0, 64).Select(static value => (byte)value).ToArray());
        }

        // game.9 is the second local header; the manifest's comes first.
        var jar = buffer.ToArray();
        var span = jar.AsSpan();
        var local = span[4..].IndexOf(new byte[] { 0x50, 0x4b, 0x03, 0x04 }) + 4;
        var nameLength = BitConverter.ToUInt16(jar, local + 26);
        var extraLength = BitConverter.ToUInt16(jar, local + 28);
        if (damage == "crc")
        {
            jar[local + 30 + nameLength + extraLength] ^= 0xff; // first stored byte of game.9
            return jar;
        }

        // Method 6 (PKWARE Implode) in game.9's local header and its central directory record.
        var central = span.LastIndexOf(new byte[] { 0x50, 0x4b, 0x01, 0x02 });
        jar[local + 8] = 6;
        jar[central + 10] = 6;
        return jar;
    }

    private string[] Imported(string platform)
    {
        var root = paths.SampleBuildsDir;
        if (root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")))
        {
            return [];
        }

        using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        return document.RootElement.GetProperty("variants").EnumerateArray()
            .Where(variant => variant.GetProperty("status").GetString() == "imported" &&
                              variant.GetProperty("title").GetProperty("platform").GetString() == platform)
            .Select(variant => Path.Combine(root, variant.GetProperty("outputPath").GetString()!)).ToArray();
    }
}
