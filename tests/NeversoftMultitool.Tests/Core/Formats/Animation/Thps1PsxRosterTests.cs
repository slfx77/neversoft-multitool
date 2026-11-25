// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Audio;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class Thps1PsxRosterTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";

    [CorpusFact]
    public void TwelveRetailOutfitsIncludeTheSeparateCarreraRecord()
    {
        var exe = FindExecutable();
        var install = Path.GetDirectoryName(exe)!;
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(exe, ThpsPsxInstall.FindExecutable(install));
        var roster = ThpsPsxInstall.ReadRoster(exe, token);
        Assert.Equal(["Tony Hawk", "Bob Burnquist", "Geoff Rowley", "Bucky Lasek", "Chad Muska", "Kareem Campbell",
            "Andrew Reynolds", "Rune Glifberg", "Jamie Thomas", "Elissa Steamer", "Officer Dick", "Private Carrera"],
            roster.Select(row => row.Name));
        Assert.Equal(Enumerable.Range(0, 12), roster.Select(row => row.Index));
        Assert.Equal("burnq_2p.psx", roster[1].TwoPlayerFile);
        Assert.Equal("skater_f.psx", roster[^1].SelectBankFile);
        Assert.Equal("b_neve08.bmp", roster[^1].DefaultDeckTexture);
        var archive = ArchiveAssetBackend.TryOpen(Path.Combine(install, ThpsPsxInstall.DiscName));
        Assert.NotNull(archive);
        using var owner = archive.FileSystem;
        foreach (var row in roster)
        {
            Assert.Equal(ThpsPsxRoster.Release.Thps1, row.Game);
            Assert.Equal(row.Index == 11 ? 0x98740 : 0x94CFC + row.Index * 0x154, row.RecordOffset);
            Assert.Equal((0, 29), (row.SelectSlot, row.SelectFrames));
            var loose = ThpsPsxInstall.FindLoose(install, row);
            Assert.NotNull(loose);
            Assert.True(ThpsPsxInstall.IsLooseMember(install, loose, row));
            Assert.NotNull(ThpsPsxInstall.FindMember(archive, row));
        }
        var bytes = File.ReadAllBytes(exe);
        Assert.Empty(ThpsPsxRoster.Read(bytes, ThpsPsxRoster.Thps2ExecutableName));
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(roster[^1].RecordOffset + 0x54), uint.MaxValue);
        Assert.Empty(ThpsPsxRoster.Read(bytes));
    }

    [Theory]
    [InlineData("hawk.psx", false, 0x1E64CC11u, 180, 164, 156)]
    [InlineData("hawk.psx", true, 0x1E64CC11u, 180, 164, 156)]
    [InlineData("skater.psx", true, 0xBFA29D29u, 57, 32, 16)]
    public void NamedGameplayOutfitUsesItsOwnDeckAndCharacterSelectBank(string body, bool useDisc, uint hash,
        byte red, byte green, byte blue)
    {
        var exe = FindExecutable();
        var install = Path.GetDirectoryName(exe)!;
        var token = TestContext.Current.CancellationToken;
        var row = Assert.Single(ThpsPsxInstall.ReadRoster(exe, token), r => r.GameplayFile == body);
        Assert.Equal(hash, row.DeckTextureChecksum);
        var archive = useDisc ? ArchiveAssetBackend.TryOpen(Path.Combine(install, ThpsPsxInstall.DiscName)) : null;
        using var owner = archive?.FileSystem;
        AssetSource? source = useDisc ? ThpsPsxInstall.FindMember(archive, row)
            : new FileSystemAssetSource(ThpsPsxInstall.FindLoose(install, row)!);
        Assert.NotNull(source);
        var data = source.ReadBytes();
        var model = PsxMeshFile.Parse(data);
        Assert.NotNull(model);
        var action = ThpsPsxSkaterPose.TryRead(source, model, row, token);
        Assert.NotNull(action);
        Assert.Equal((19, 29), (action.Animation.BoneCount, action.Animation.FrameCount));
        var resolve = ThpsPsxDeck.Bind(data, model, source, row, _ => null);
        Assert.Null(resolve(0));
        using var deck = Image.Load<Rgba32>(resolve(hash)!);
        Assert.Equal(new Rgba32(red, green, blue, 253), deck[10, 14]);
        using var observed = new MeshThumbnailIdentitySource(source, token);
        var tileResolver = ThpsPsxDeck.Bind(data, model, observed, row, _ => null);
        Assert.Equal(resolve(hash), tileResolver(hash));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PackedDeckCopiesAreAcceptedOnlyWhenIdentical(bool equal)
    {
        using var directory = new AudioConversionTestDirectory();
        var wad = Path.Combine(directory.Path, ThpsPsxInstall.DiscName);
        File.WriteAllBytes(wad, [1, 2, 42, equal ? (byte)42 : (byte)43]);
        File.WriteAllBytes(Path.ChangeExtension(wad, ".hed"), WadRetainedArchiveFixture.Ps1Index(
            ("hawk.psx", 0, 1), ("hawk_fe.psx", 1, 1), ("b_hawk02.bmp", 2, 1), ("b_hawk02.bmp", 3, 1)));
        var archive = ArchiveAssetBackend.TryOpen(wad);
        Assert.NotNull(archive);
        using var owner = archive.FileSystem;
        var row = new ThpsPsxRoster.Entry(0, 0, "Tony Hawk", "hawk.psx", null, null, "b1hawk02.bmp", 0, 29)
            { Game = ThpsPsxRoster.Release.Thps1, SelectBankFile = "hawk_fe.psx" };
        var member = ThpsPsxInstall.FindMember(archive, row);
        if (equal)
        {
            Assert.NotNull(member);
            Assert.Equal(new byte[] { 42 }, ThpsPsxInstall.ReadStockDeck(member, row));
        }
        else
        {
            Assert.Null(member);
        }
    }

    private string FindExecutable()
    {
        var path = paths.FindSampleFile(Build, ThpsPsxRoster.Thps1ExecutableName);
        Assert.SkipWhen(path is null, "The original US THPS1 PlayStation release is unavailable.");
        return path;
    }
}
