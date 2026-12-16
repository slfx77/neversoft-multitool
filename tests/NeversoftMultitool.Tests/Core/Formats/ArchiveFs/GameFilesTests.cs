// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using Xunit;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>A game's files have the same places in its archive as in an unpacked copy.</summary>
public sealed class GameFilesTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";
    private const string XboxBuild = "Tony Hawk's Underground 2 (2004-8-25, Xbox - Final)";

    [Theory]
    [InlineData("scripts/profile_ped.qb")]
    [InlineData("PRE/skeletons/Skeletons/Anl_Rat.ske")] // In the package pre\skeletons.pre.
    [InlineData("models/nobody.skin.ps2")]
    [InlineData("pre/nothing/models/nobody.skin.ps2")]
    public void AFileIsTheSameInBoth(string place)
    {
        var (folder, archive, packed) = Open();
        using (archive)
        using (packed)
        {
            Assert.Equal(folder.Has(place), packed.Has(place));
            Assert.Equal(folder.Read(place), packed.Read(place));
            Assert.Equal(!place.Contains("nobody", StringComparison.Ordinal), packed.Has(place));
        }
    }

    [Fact]
    public void AFolderHasTheSameFilesInBoth()
    {
        var (folder, archive, packed) = Open();
        using (archive)
        using (packed)
        {
            var scripts = packed.Below("scripts", ".qb");

            Assert.NotEmpty(scripts);
            Assert.Equal(folder.Below("scripts", ".qb"), scripts, StringComparer.OrdinalIgnoreCase);
            Assert.Empty(packed.Below("nowhere", ".qb"));
            Assert.Empty(folder.Below("nowhere", ".qb"));
        }
    }

    [Fact]
    public void ALevelSaysWhereItsGameIs()
    {
        var scene = Path.Combine("game", "Levels", "NJ", "NJ.geom.ps2");

        var found = GameFiles.OfLevel(new FileSystemAssetSource(scene));

        Assert.Equal(("game", "Levels/NJ"), (Path.GetFileName(found?.Files.Name), found?.Folder));
        Assert.Null(GameFiles.OfLevel(new FileSystemAssetSource(Path.Combine(Path.GetPathRoot(Path.GetFullPath("."))!, "NJ.geom.ps2"))));
    }

    /// <summary>The Xbox game has its packages on the disc. A package gives the files that an unpacked copy has in a folder.</summary>
    [Fact]
    public void APackageOnTheDiscIsTheSameAsItsFolder()
    {
        var package = paths.FindSampleFile(XboxBuild, "BO_scripts.prx");
        Assert.SkipWhen(package is null, "The game is not available");
        var disc = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(disc, "pre"));
        try
        {
            File.Copy(package, Path.Combine(disc, "pre", "BO_scripts.prx"));
            using var folder = new GameFolder(Path.GetDirectoryName(Path.GetDirectoryName(package))!);
            using var packed = new GameFolder(disc);

            Assert.NotNull(packed.Read("pre/BO_scripts/levels/BO/BO.qb"));
            Assert.Equal(folder.Read("pre/BO_scripts/levels/BO/BO.qb"), packed.Read("pre/bo_scripts/Levels/bo/bo.qb"));
            Assert.Equal(folder.Below("pre/BO_scripts/anims", ".ska.xbx"), packed.Below("pre/BO_scripts/anims", ".ska.xbx"), StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(disc, true);
        }
    }

    [Fact]
    public void ALevelInAPackageOnTheDiscBelongsToTheDisc()
    {
        var package = paths.FindSampleFile(XboxBuild, "BOscn.prx");
        Assert.SkipWhen(package is null, "The game is not available");
        var archive = ArchiveAssetBackend.TryOpen(package)!;
        using var files = archive.FileSystem;
        var scene = files.Entries.Single(static entry => entry.FullName.EndsWith("BO.scn.xbx", StringComparison.OrdinalIgnoreCase));

        var found = GameFiles.OfLevel(new ArchiveAssetSource(archive, scene));

        Assert.Equal((Path.GetDirectoryName(Path.GetDirectoryName(package)), "pre/BOscn/levels/BO"), (found?.Files.Name, found?.Folder), NameComparer);
        found?.Files.Dispose();
    }

    private static bool NameComparer((string? Root, string? Folder) first, (string? Root, string? Folder) second) =>
        string.Equals(first.Root, second.Root, StringComparison.OrdinalIgnoreCase) && string.Equals(first.Folder, second.Folder, StringComparison.OrdinalIgnoreCase);

    private (GameFiles Folder, IArchiveFileSystem Archive, GameFiles Packed) Open()
    {
        var wad = paths.FindSampleFile(Build, "SKATE4.WAD");
        Assert.SkipWhen(wad is null, "The game is not available");
        var archive = ArchiveFileSystem.TryOpen(wad)!;
        return (new GameFolder(Path.ChangeExtension(wad, null)), archive, new GameArchive(archive));
    }
}
