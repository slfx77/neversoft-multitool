// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture.Ngc;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Ngc;

public sealed class NgcWiiTiledTextureTests(TestPaths paths)
{
    [CorpusFact]
    public void AlpsParentBankRetainsTheOriginalCmprAndIa8Ordinals()
    {
        const string build = "Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)";
        var path = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(build),
            "worlds", "worldZones", "z_alp08", "z_alp08.pak.ngc");
        Assert.SkipUnless(File.Exists(path), "The original Alps Wii zone is unavailable.");
        using var archive = ArchiveFileSystem.TryOpen(path);
        Assert.NotNull(archive);
        var backend = ArchiveAssetBackend.TryBorrowLegacy(archive);
        Assert.NotNull(backend);
        var geometry = Assert.Single(backend.Entries, entry => entry.PakTypeHash == 0x7EA7357Bu);
        var source = new ArchiveAssetSource(backend, geometry);
        Assert.True(NintendoGeometryTextureParent.TrySelect(source, out var texture));
        Assert.NotNull(texture);
        var result = NgcTexFile.Parse(backend.ReadEntryBytes(texture));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(30, result.Textures.Count);
        Assert.Equal(0x03E7D56Bu, result.Textures[21].Checksum);
        var indirect = result.Textures[23];
        Assert.Equal(0x7E09405Eu, indirect.Checksum);
        Assert.Equal(128, indirect.Width);
        Assert.Equal(128, indirect.Height);
        Assert.NotNull(indirect.Pixels);
        Assert.Equal(new byte[] { 122, 122, 122, 137 }, indirect.Pixels[..4]);
        Assert.Equal(new byte[] { 116, 116, 116, 136 }, indirect.Pixels[(127 * 4)..(128 * 4)]);
        var bank = MeshCompanionResolver.BuildNgcSceneTextureBank(source, "z_alp08", useArchiveTextureParent: true);
        Assert.NotNull(bank);
        Assert.NotEmpty(bank.ResolveTexture(22u)!);
    }

    [Theory]
    [InlineData(3, 44, 31u)]
    [InlineData(6, 12, 63u)]
    public void TiledDictionaryRejectsATruncatedMip(byte gxFormat, byte dictionaryFormat, uint dataSize)
    {
        var bytes = NgcTexTestBuilder.CreateDictionary();
        Array.Resize(ref bytes, 104);
        var record = bytes.AsSpan(8, 32);
        record[12] = 1;
        record[13] = gxFormat;
        record[14] = dictionaryFormat;
        BinaryPrimitives.WriteUInt32BigEndian(record[16..], dataSize);

        var result = NgcTexFile.Parse(bytes);

        Assert.False(result.Success);
        Assert.Contains("mip chain", result.ErrorMessage, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(8u)]
    [InlineData(80u)]
    [InlineData(160u)]
    public void SeparateRgba8RangeMustAvoidTheDirectoryAndBaseImage(uint sideOffset)
    {
        var bytes = NgcTexTestBuilder.CreateDictionary(formatA: 6, formatB: 12);
        Array.Resize(ref bytes, 176);
        var record = bytes.AsSpan(8, 32);
        BinaryPrimitives.WriteUInt32BigEndian(record[16..], 64);
        BinaryPrimitives.WriteUInt32BigEndian(record[20..], 112);
        BinaryPrimitives.WriteUInt32BigEndian(record[24..], sideOffset);

        var result = NgcTexFile.Parse(bytes);

        Assert.False(result.Success);
        Assert.Contains("separate RGBA8 mip range", result.ErrorMessage, StringComparison.Ordinal);
    }
}
