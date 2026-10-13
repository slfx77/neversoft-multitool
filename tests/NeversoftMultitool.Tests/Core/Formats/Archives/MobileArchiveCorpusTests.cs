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
            using var archive = ArchiveFileSystem.TryOpen(Path.Combine(directory, "original.jar"));
            Assert.NotNull(archive);
            Assert.Equal(ArchiveAssetType.Jar, archive.Type);
            foreach (var entry in archive.Entries)
            {
                var expectedPath = Path.Combine(directory, "Contents", entry.FullName);
                Assert.True(File.Exists(expectedPath), expectedPath);
                Assert.Equal(File.ReadAllBytes(expectedPath), archive.ReadEntry(entry));
            }
        }

        Assert.Equal(197, packages.Length);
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
            using var jar = ArchiveFileSystem.TryOpen(Path.Combine(directory, "original.jar"));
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

        Assert.Equal(611, bundleCount);
        Assert.Equal(21026, memberCount);
        Assert.Equal(7569, pngCount);
        Assert.Equal(832, midiCount);
        Assert.Equal(69, otaCount);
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

    [Fact]
    public void DamagedJars_CannotBeFullyReadThroughSharedBackend()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var damaged = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(variant => variant.GetProperty("status").GetString() == "quarantined").ToArray();
        Assert.Equal(2, damaged.Length);
        foreach (var variant in damaged)
        {
            var path = Path.Combine(root, variant.GetProperty("outputPath").GetString()!, "original.jar");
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