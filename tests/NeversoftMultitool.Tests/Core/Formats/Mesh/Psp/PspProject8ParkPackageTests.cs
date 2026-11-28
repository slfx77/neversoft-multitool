// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Script;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspProject8ParkPackageTests(TestPaths paths)
{
    private const string Manifest = "scripts/game/levels.qb.psp";
    private const string Menu = "scripts/game/menu/gamemenu_levelselect.qb.psp";
    private const string ArtPackage = "pak/levelselect/levelselect.pak.psp";
    private const uint ManifestKey = 0x4F34B4DB;
    private const uint MenuKey = 0x802AA89E;
    private const uint ImageType = 0xDAD5E950;
    private const uint PosterKey = 0xBADC0001;
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly byte[] Pixels = [255, 0, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255, 255, 255, 255, 255];

    [CorpusTheory]
    [InlineData("Tony Hawk's Project 8 (2006-10-15, PSP - Final)")]
    [InlineData("Tony Hawk's Project 8 (2007-2-17, PSP - Rev1)")]
    public void OriginalSplitScriptsPosterAndClassicLoadingImageReachExistingFitter(string build)
    {
        var root = RetailRoot(build);
        var sources = new PspRemixParkSources(root);
        var scripts = PspProject8ParkPackage.ReadScripts(sources, Token);
        Assert.NotNull(scripts);
        Assert.True(PspLevelCompositionManifest.TryParse(scripts.Value.Manifest,
            PspLevelCompositionManifest.Game.Project8, out var levels, Token));
        Assert.NotEmpty(levels);
        Assert.NotEmpty(scripts.Value.Menu.Tokens);
        Assert.Equal(scripts.Value.Manifest.Tokens.Count, PspProject8ParkPackage.ReadManifest(sources, Token)!.Tokens.Count);
        var artwork = PspProject8ParkPackage.ReadArtwork(sources, Token);
        Assert.NotNull(artwork);
        // Original levelselect PAK +0x160 selects the 128-square poster at +0xB790.
        var poster = artwork.Find(0xB5A18C2E, "loadscrn_generic", Token);
        Assert.NotNull(poster);
        Assert.Contains("levelselect.pak.psp::", poster.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Same(poster, artwork.Find(0xB5A18C2E, null, Token));
        var original = PspImgFile.Parse(poster.ReadBytes());
        Assert.True(original.Success, original.ErrorMessage);
        var fitted = PspRemixParkArtwork.Read(poster, 128, Token);
        Assert.Equal(128, fitted.Width);
        Assert.Equal(128, fitted.Height);
        Assert.Equal(original.Textures[0].Pixels, fitted.Pixels.ToArray());
        var loading = artwork.Find(null, "loadscrn_marseilles", Token);
        Assert.NotNull(loading);
        Assert.EndsWith("images" + Path.DirectorySeparatorChar + "loadscrn_marseilles.img.psp", loading.DisplayName,
            StringComparison.OrdinalIgnoreCase);
        var loadingPixels = PspRemixParkArtwork.Read(loading, 96, Token);
        Assert.InRange(loadingPixels.Width, 1, 96);
        Assert.InRange(loadingPixels.Height, 1, 96);
        Assert.Contains(loadingPixels.Pixels.ToArray(), value => value != 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpandedScriptsPreserveEnvelopeByteOrderAndDoNotNeedMenuForRawManifest(bool bigEndianSize)
    {
        using var fixture = new ScriptSourceScannerFixture();
        var source = new PspRemixParkSources(fixture.DirectoryPath);
        await fixture.WriteFileAsync("pak/qb.pak/" + Manifest, Qb(bigEndianSize), Token);
        Assert.NotNull(PspProject8ParkPackage.ReadManifest(source, Token));
        Assert.Null(PspProject8ParkPackage.ReadScripts(source, Token));
        await fixture.WriteFileAsync("pak/qb.pak/" + Menu, Qb(bigEndianSize), Token);
        Assert.NotNull(PspProject8ParkPackage.ReadScripts(source, Token));
    }

    [Theory]
    [InlineData("missing-menu")]
    [InlineData("duplicate-key")]
    [InlineData("duplicate-path")]
    [InlineData("wrong-type")]
    public async Task OriginalPakIsAuthoritativeAndAmbiguousScriptIdentityIsRejected(string failure)
    {
        using var fixture = new ScriptSourceScannerFixture();
        var source = new PspRemixParkSources(fixture.DirectoryPath);
        await fixture.WriteFileAsync("pak/qb.pak/" + Manifest, Qb(false), Token);
        await fixture.WriteFileAsync("pak/qb.pak/" + Menu, Qb(false), Token);
        var entries = new List<(string Name, uint Type, uint Key, byte[] Bytes)>
        {
            (Manifest, PakRetainedArchiveFixture.QbType, ManifestKey, Qb(false))
        };
        if (failure != "missing-menu")
        {
            entries.Add((Menu, PakRetainedArchiveFixture.QbType, MenuKey, Qb(false)));
        }
        if (failure == "duplicate-key")
        {
            entries.Add(("scripts/other.qb.psp", PakRetainedArchiveFixture.QbType, ManifestKey, Qb(false)));
        }
        if (failure == "duplicate-path")
        {
            entries.Add((Manifest, PakRetainedArchiveFixture.QbType, 0x12345678, Qb(false)));
        }
        if (failure == "wrong-type")
        {
            entries[0] = (Manifest, ImageType, ManifestKey, Qb(false));
        }
        await fixture.WriteFileAsync("pak/qb.pak.psp", Pak(entries.ToArray()), Token);
        Assert.Null(PspProject8ParkPackage.ReadScripts(source, Token));
        if (failure == "missing-menu")
        {
            Assert.NotNull(PspProject8ParkPackage.ReadManifest(source, Token));
        }
        else
        {
            Assert.Null(PspProject8ParkPackage.ReadManifest(source, Token));
        }
    }

    [Fact]
    public async Task BorrowedWadRejectsDuplicatePabAndRetainsItsOwnCursor()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var pak = Pak((Manifest, PakRetainedArchiveFixture.QbType, ManifestKey, Qb(false)),
            (Menu, PakRetainedArchiveFixture.QbType, MenuKey, Qb(false)));
        var path = await WriteWad(fixture, ("pak/qb.pak.psp", pak),
            ("pak/qb.pab.psp", new byte[64]), ("PAK/QB.PAB.PSP", new byte[64]));
        var wad = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(wad);
        using var owner = wad.FileSystem;
        var sources = new PspRemixParkSources(wad);
        Assert.Null(PspProject8ParkPackage.ReadScripts(sources, Token));
        using var retained = sources.FindFile("pak/qb.pak.psp")!.OpenRead(Token);
        Assert.Equal(pak[0], retained.ReadByte());
    }

    [Fact]
    public async Task CallbackFailureAndCancellationRetireOwnedPackageBeforeReturning()
    {
        using var fixture = new ScriptSourceScannerFixture();
        var path = await fixture.WriteFileAsync("pak/qb.pak.psp",
            Pak((Manifest, PakRetainedArchiveFixture.QbType, ManifestKey, Qb(false))), Token);
        var source = new FileSystemAssetSource(path);
        var failure = new InvalidOperationException("caller failure");
        Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => PspProject8ParkPackage.ReadPackage<object>(
            source, _ => throw failure, Token)));
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(Token);
        Assert.Throws<OperationCanceledException>(() => PspProject8ParkPackage.ReadPackage(source, _ =>
        {
            cancellation.Cancel();
            return new object();
        }, cancellation.Token));
        using var exclusive = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.True(exclusive.Length > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PosterIdentityAndSourcePixelsArePreservedAndCollisionDoesNotBecomeFallback(bool duplicate)
    {
        using var fixture = new ScriptSourceScannerFixture();
        var image = Image(4, PspImgFile.Project8FinalBuildWord);
        var entries = new List<(string Name, uint Type, uint Key, byte[] Bytes)> { ("images/poster.img.psp", ImageType, PosterKey, image) };
        if (duplicate)
        {
            entries.Add(("images/different.img.psp", ImageType, PosterKey, image));
        }
        await fixture.WriteFileAsync(ArtPackage, Pak(entries.ToArray()), Token);
        await fixture.WriteFileAsync("images/loadscrn_classic.img.psp", image, Token);
        var artwork = PspProject8ParkPackage.ReadArtwork(new PspRemixParkSources(fixture.DirectoryPath), Token);
        Assert.NotNull(artwork);
        var poster = artwork.Find(PosterKey, "loadscrn_classic", Token);
        if (duplicate)
        {
            Assert.Null(poster);
        }
        else
        {
            Assert.NotNull(poster);
            Assert.Same(poster, artwork.Find(PosterKey, null, Token));
            var decoded = PspRemixParkArtwork.Read(poster, 2, Token);
            Assert.Equal(Pixels, decoded.Pixels.ToArray());
        }
        Assert.NotNull(artwork.Find(0x12345678, "loadscrn_classic", Token));
        Assert.Null(artwork.Find(null, "../loadscrn_classic", Token));
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        Assert.Throws<OperationCanceledException>(() => artwork.Find(PosterKey, null, cancelled.Token));
    }

    [Fact]
    public void ExistingRemixSizeGuardAndKnownProject8BuildGuardRemainDistinct()
    {
        var remix = new BufferedAssetSource("small Remix", "sign.img.psp", Image(2, PspImgFile.PspBuildWord));
        Assert.Throws<InvalidDataException>(() => PspRemixParkArtwork.Read(remix, 2, Token));
        var unknown = new BufferedAssetSource("unknown P8", "poster.img.psp", Image(4, 0x12345678));
        Assert.Throws<InvalidDataException>(() => PspRemixParkArtwork.Read(unknown, 2, Token));
        var oversized = Image(4, PspImgFile.Project8FinalBuildWord);
        BinaryPrimitives.WriteUInt32LittleEndian(oversized.AsSpan(8), 11);
        Assert.Throws<InvalidDataException>(() => PspRemixParkArtwork.Read(
            new BufferedAssetSource("oversized", "poster.img.psp", oversized), 2, Token));
    }

    private static byte[] Image(uint version, uint build)
    {
        var bytes = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, version);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), build);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(28), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(30), 2);
        Pixels.CopyTo(bytes, 32);
        return bytes;
    }

    private static byte[] Qb(bool bigEndianSize)
    {
        byte[] bytes = [0, 0, 0, 0, 28, 0, 0, 0, 0x1C, 0x08, 0x02, 0x04, 0x10, 0x04, 0x08, 0x0C,
            0x0C, 0x08, 0x02, 0x04, 0x14, 0x02, 0x04, 0x0C, 0x10, 0x10, 0x0C, 0];
        if (bigEndianSize)
        {
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 28);
        }
        return bytes;
    }

    private static byte[] Pak(params (string Name, uint Type, uint Key, byte[] Bytes)[] entries)
    {
        var bytes = PakRetainedArchiveFixture.Stored(false, true,
            entries.Select(entry => (entry.Name, entry.Type, entry.Key, entry.Bytes)).ToArray());
        for (var index = 0; index < entries.Length; index++)
        {
            // Native PSP runtime asset checksum is the original +0x0C word.
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 192 + 12), entries[index].Key);
        }
        return bytes;
    }

    private static async Task<string> WriteWad(ScriptSourceScannerFixture fixture, params (string Name, byte[] Bytes)[] entries)
    {
        using var index = new MemoryStream();
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(index, Encoding.ASCII, true))
        {
            foreach (var entry in entries)
            {
                // Retail PSP uses the THUG-style HED with a full path after the offset and size.
                writer.Write(checked((uint)data.Position));
                writer.Write(checked((uint)entry.Bytes.Length));
                writer.Write(Encoding.ASCII.GetBytes(entry.Name + "\0"));
                writer.Write(new byte[(4 - index.Position % 4) % 4]);
                data.Write(entry.Bytes);
            }
            writer.Write(uint.MaxValue);
        }
        await fixture.WriteFileAsync("datap.HED", index.ToArray(), Token);
        return await fixture.WriteFileAsync("datap.WAD", data.ToArray(), Token);
    }

    private string RetailRoot(string build)
    {
        Assert.SkipWhen(paths.SampleBuildsDir == null, "Project 8 PSP corpus is unavailable.");
        var root = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(build), "PSP_GAME", "USRDIR", "datap");
        Assert.SkipUnless(File.Exists(Path.Combine(root, "pak/qb.pak.psp")), "Project 8 PSP scripts are unavailable.");
        return root;
    }
}
