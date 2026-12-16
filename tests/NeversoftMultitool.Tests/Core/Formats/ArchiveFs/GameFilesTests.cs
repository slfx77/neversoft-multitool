// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using Xunit;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>A game's files have the same places in its archive as in an unpacked copy.</summary>
public sealed class GameFilesTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";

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

    private (GameFiles Folder, IArchiveFileSystem Archive, GameFiles Packed) Open()
    {
        var wad = paths.FindSampleFile(Build, "SKATE4.WAD");
        Assert.SkipWhen(wad is null, "The game is not available");
        var archive = ArchiveFileSystem.TryOpen(wad)!;
        return (new GameFolder(Path.ChangeExtension(wad, null)), archive, new GameArchive(archive));
    }
}
