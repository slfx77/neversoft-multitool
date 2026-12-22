// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>The packages of Disney's Extreme Skate Adventure for the GameCube, whose numbers have the byte order of the console.</summary>
public sealed class GameCubePreArchiveTests(TestPaths paths)
{
    [Fact]
    public void GetFileList_ReadsAPackageOfTheGameCube()
    {
        var data = Package("models\\arrow\\x.qb", [1, 2, 3, 4, 5]);

        Assert.True(CompressedPreArchive.IsCompressedPre(data));
        var entry = Assert.Single(CompressedPreArchive.GetFileList(data));
        Assert.EndsWith("x.qb", entry.FullName, StringComparison.Ordinal);
        Assert.Equal(5, entry.Size);
    }

    [Fact]
    public void GetExtractionStem_KeepsTheExtensionOnlyOfAGermanPackage()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var file = Path.Combine(folder.FullName, "Bits.prg");
            File.WriteAllBytes(file, Package("x.qb", [1]));
            Assert.Equal("Bits", ArchiveNaming.GetExtractionStem(file));
            Assert.Equal("Bits.prg", ArchiveNaming.GetExtractionStem(Path.Combine(folder.FullName, "german", "Bits.prg")));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [CorpusFact]
    public void GetFileList_ReadsEveryPackageOfTheDisc()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The sample builds are unavailable.");
        var folder = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName("Disney's Extreme Skate Adventure (2003-9-3, GC - Final)"), "pre");
        Assert.SkipWhen(!Directory.Exists(folder), "The GameCube game is unavailable.");

        var packages = Directory.GetFiles(folder, "*.prg");
        Assert.Equal(69, packages.Length);
        Assert.Equal(5616, packages.Sum(static package => CompressedPreArchive.GetFileList(package).Count));
    }

    private static byte[] Package(string name, byte[] file)
    {
        var text = Encoding.ASCII.GetBytes(name + "\0");
        var names = text.Length + 3 & ~3;
        var data = new byte[24 + names + (file.Length + 3 & ~3)];
        uint[] words = [(uint)data.Length, 0xABCD0002, 1, (uint)file.Length, 0, (uint)names << 16];
        for (var i = 0; i < words.Length; i++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(i * 4), words[i]);
        }

        text.CopyTo(data, 24);
        file.CopyTo(data, 24 + names);
        return data;
    }
}
