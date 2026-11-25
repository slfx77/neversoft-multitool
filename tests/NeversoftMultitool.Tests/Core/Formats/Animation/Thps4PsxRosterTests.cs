// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Tests.Core.Formats.Audio;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class Thps4PsxRosterTests(TestPaths paths)
{
    [CorpusFact]
    public void EveryOriginalOutfitBindsItsSelectActionAndResolvesItsDeckFromDiscAndPriorExtractions()
    {
        const string build = "Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)";
        var exe = paths.FindSampleFile(build, ThpsPsxRoster.Thps4ExecutableName);
        Assert.SkipWhen(exe is null, "The original US THPS4 PlayStation release is unavailable.");
        var install = Path.GetDirectoryName(exe)!;
        var token = TestContext.Current.CancellationToken;
        var roster = ThpsPsxInstall.ReadRoster(exe, token);
        Assert.Equal(["Tony Hawk", "Steve Caballero", "Kareem Campbell", "Rune Glifberg", "Eric Koston",
            "Bucky Lasek", "Rodney Mullen", "Chad Muska", "Andrew Reynolds", "Geoff Rowley", "Elissa Steamer",
            "Jamie Thomas", "Bob Burnquist", "Little Person", "Bam Margera"], roster.Select(row => row.Name));
        Assert.Equal(Enumerable.Range(0, 13).Concat([16, 17]), roster.Select(row => row.Index));
        var wad = FileSystemAssetSource.FindRelativeFile(install, ThpsPsxInstall.DiscName);
        Assert.NotNull(wad);
        var disc = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(disc);
        using var owner = disc.FileSystem;
        foreach (var row in roster)
        {
            Assert.Equal(ThpsPsxRoster.Release.Thps4, row.Game);
            Assert.Equal(row.GameplayFile == "steam2.psx" ? (1, 46) : (0, 49), (row.SelectSlot, row.SelectFrames));
            var packed = ThpsPsxInstall.FindMember(disc, row);
            Assert.NotNull(packed);
            var expected = packed.TryReadRelativeCompanion(row.DefaultDeckTexture);
            Assert.NotNull(expected);
            var loose = ThpsPsxInstall.FindLoose(install, row);
            Assert.NotNull(loose);
            Assert.Equal(expected, ThpsPsxInstall.ReadStockDeck(new FileSystemAssetSource(loose), row));
            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = packed, SourceKind = ModelSourceKind.Psx, FileName = row.GameplayFile,
                OutputStem = Path.GetFileNameWithoutExtension(row.GameplayFile), PsxSkater = row, CancellationToken = token
            });
            Assert.NotEmpty(document.Textures);
            Assert.Equal(19, Assert.Single(document.Skeletons).Bones.Count);
            var clip = Assert.Single(document.Animations);
            Assert.Equal(PsxSkaterSelectPose.ClipName, clip.Name);
            Assert.Equal((row.SelectFrames - 1) / 30f, clip.Channels.Max(channel => channel.Times[^1]), 5);

            if (row.GameplayFile == "muska2.psx")
            {
                var model = PsxMeshFile.Parse(packed.ReadBytes());
                Assert.NotNull(model);
                // muska_head is lowercase even though the other 18 parts use Muska_.
                var head = Array.IndexOf(model.MeshNameHashes, 0xD66ABDDAu);
                Assert.Equal(15, head);
                model.MeshNameHashes[head] = NeversoftMultitool.Core.QbKey.QbKey.Hash("Muska_head");
                Assert.Null(ThpsPsxSkaterPose.TryRead(packed, model, row, token));
            }
        }
    }

    [Fact]
    public void OldAndNewLooseDeckNamesMustResolveToTheSameLocalArtwork()
    {
        using var folder = new AudioConversionTestDirectory();
        var row = new ThpsPsxRoster.Entry(16, 0, "Little Person", "secret1.psx", "secre1_L.psx",
            "secret1b.psx", "s2dLP01n.bmp", 0, 49) { Game = ThpsPsxRoster.Release.Thps4 };
        foreach (var name in new[] { row.GameplayFile, "secret1.psh", "anims_fe.psx", "anims_fe.psh" })
            File.WriteAllBytes(Path.Combine(folder.Path, name), [1]);
        var source = new FileSystemAssetSource(Path.Combine(folder.Path, row.GameplayFile));
        var named = Path.Combine(folder.Path, row.DefaultDeckTexture);
        var alias = Path.Combine(folder.Path, "193E7281.dat");

        Check(null);
        File.WriteAllBytes(alias, [2]);
        Check([2]);
        File.WriteAllBytes(named, [2]);
        Check([2]);
        File.WriteAllBytes(named, [3]);
        Check(null);
        File.Delete(alias);
        Check([3]);

        var caseVariant = Path.Combine(folder.Path, row.DefaultDeckTexture.ToUpperInvariant());
        if (!File.Exists(caseVariant))
        {
            File.WriteAllBytes(alias, [3]);
            File.WriteAllBytes(caseVariant, [3]);
            Check(null);
            File.Delete(caseVariant);
            File.Delete(alias);
        }
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(alias, named);
            Check(null);
        }

        void Check(byte[]? expected)
        {
            Assert.Equal(expected is null ? null : source.DisplayName, ThpsPsxInstall.FindLoose(folder.Path, row));
            Assert.Equal(expected, ThpsPsxInstall.ReadStockDeck(source, row));
            using var observer = new MeshThumbnailIdentitySource(source, TestContext.Current.CancellationToken);
            Assert.Equal(expected, observer.ReadStockDeck(row));
        }
    }
}
