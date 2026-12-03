// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspRemixSkaterPortraitTests(TestPaths paths)
{
    private const string Game = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private static readonly string[] FixedMenu =
    [
        "Tony Hawk", "Bob Burnquist", "Eric Koston", "Bam Margera", "Rodney Mullen", "Chad Muska",
        "Ryan Sheckler", "Mike Vallely", "Wee-Man", "Hippie Guru", "Surfer Dude", "Ben Franklin",
        "Southern Belle", "DJ Skater", "Bull Fighter", "Voltraman", "Graffiti Tagger", "Shrimp Vendor",
        "Janitor", "Hi-Roller", "Jester"
    ];

    [CorpusTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BothOriginalLayoutsHaveTheFixedMenuAndExportExactHawkArt(bool packed)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Remix PSP samples unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game));
        var usrdir = Path.Combine(install, "PSP_GAME", "USRDIR");
        var original = Path.Combine(usrdir, "datap", "images", "mainmenusprites", "ss_hawk.img.psp");
        var wad = Path.Combine(usrdir, "datap.wad");
        Assert.SkipUnless(File.Exists(original) && (!packed || File.Exists(wad)), "Original Remix PSP sources unavailable.");
        var token = TestContext.Current.CancellationToken;
        IReadOnlyList<PspRemixSkaterPortraits.Actor> entries;
        if (packed)
        {
            var backend = ArchiveAssetBackend.TryOpen(wad);
            Assert.NotNull(backend);
            using (backend.FileSystem)
            {
                entries = PspRemixSkaterPortraits.ReadArchive(backend, token);
            }
        }
        else
        {
            entries = PspRemixSkaterPortraits.ReadFolder(install, token);
        }
        Assert.Equal(FixedMenu, entries.Select(entry => entry.Name));
        Assert.All(entries, entry =>
        {
            Assert.IsType<BufferedAssetSource>(entry.Artwork);
            Assert.Contains("MainmenuSprites.pre", entry.Artwork.DisplayName, StringComparison.OrdinalIgnoreCase);
        });
        var hawk = entries[0];
        Assert.Equal("hawk", hawk.Id);
        Assert.EndsWith("ss_hawk.img.psp", hawk.Artwork.DisplayName, StringComparison.OrdinalIgnoreCase);
        var expected = Assert.Single(PspImgFile.Parse(File.ReadAllBytes(original)).Textures);
        var actual = PspRemixSkaterPortraits.ReadImage(hawk.Artwork, token);
        Assert.Equal(32, actual.Width);
        Assert.Equal(64, actual.Height);
        Assert.Equal(expected.Pixels, actual.Pixels.ToArray());

        const string prefix = "nmt-remix-actor-cli-";
        var directory = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var command = ActorThumbnailsCommand.Create().Parse(
                [packed ? wad : install, "-o", directory.FullName, "--size", "64"]);
            Assert.Empty(command.Errors);
            Assert.Equal(0, await command.InvokeAsync(new InvocationConfiguration(), token));
            Assert.Equal(entries.Select(actor => actor.Id + ".png").Order(),
                directory.EnumerateFiles("*.png").Select(file => file.Name).Order());
            using var png = File.OpenRead(Path.Combine(directory.FullName, "hawk.png"));
            var exported = ImageFrameDecoder.DecodeFirstFrame(png, "PNG", validateCompleteImage: true, skipMetadata: false);
            Assert.Equal((32, 64), (exported.Width, exported.Height));
            Assert.Equal(expected.Pixels, exported.Pixels.ToArray());
        }
        finally
        {
            TestDirectoryCleanup.Delete(directory.FullName, Path.GetTempPath(), prefix);
        }
    }

    [CorpusFact]
    public void ExtractedProfileUsesOnlyLoadedSelectableImagesFromItsOwnDataTree()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Remix PSP samples unavailable.");
        var original = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Game), "PSP_GAME", "USRDIR", "datap");
        const string profile = "scripts/game/skater/skater_profile.qb";
        Assert.SkipUnless(File.Exists(Path.Combine(original, profile)), "Original Remix PSP scripts unavailable.");
        var token = TestContext.Current.CancellationToken;
        var temporary = Directory.CreateTempSubdirectory("nmt-remix-portraits-");
        try
        {
            var data = Path.Combine(temporary.FullName, "datap");
            Copy(profile);
            Copy("scripts/game/menu/skateshop.qb");
            Copy("scripts/game/menu/sprites.qb");
            var first = Copy("images/mainmenusprites/ss_hawk.img.psp");
            var second = Copy("images/mainmenusprites/ss_burnquist.img.psp");
            Copy("images/mainmenusprites/ss_questionmark.img.psp");
            File.WriteAllBytes(second, [0]);
            var declared = PspRemixSkaterPortraits.ReadFolder(Path.Combine(data, profile), token);
            var hawk = Assert.Single(declared);
            Assert.Equal("hawk", hawk.Id);
            var originalBytes = File.ReadAllBytes(first);
            File.WriteAllBytes(first, [0]);
            Assert.Equal(originalBytes, hawk.Artwork.ReadBytes());

            string Copy(string relative)
            {
                var path = Path.Combine(data, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.Copy(Path.Combine(original, relative), path);
                return path;
            }
        }
        finally
        {
            temporary.Delete(true);
        }
    }

    [Fact]
    public void PortraitsRejectOtherPspVersionsAndUnboundedExtentsBeforeDecode()
    {
        var token = TestContext.Current.CancellationToken;
        var data = new byte[32];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 4);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), PspImgFile.Project8FinalBuildWord);
        data[8] = 5;
        data[12] = 6;
        Assert.Throws<InvalidDataException>(() => Read());
        BinaryPrimitives.WriteUInt32LittleEndian(data, 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), PspImgFile.PspBuildWord);
        data[8] = 31;
        Assert.Throws<InvalidDataException>(() => Read());

        void Read() => PspRemixSkaterPortraits.ReadImage(new BufferedAssetSource("test", "ss_icon.img.psp", data), token);
    }
}
