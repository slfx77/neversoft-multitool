using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Texture.Ps1;
using NeversoftMultitool.Core.Formats.Texture.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Texture.Psx;

public sealed class PsxFinalAlignmentTests(TestPaths paths)
{
    private const uint TextureId = 0x12345678;

    [Theory]
    [InlineData(16u)]
    [InlineData(256u)]
    public void FinalRecord_AllPixelsWithoutAlignment_EnumeratesPreviewsAndExports(uint paletteSize)
    {
        var data = CreateLibrary(paletteSize, 2);
        Assert.Single(PsxLibrary.EnumerateTextures(data));
        var preview = PsxLibrary.ExtractTextureAt(data, 0, "final.psx");
        Assert.NotNull(preview);
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 0, 0, 255 }, preview.Value.Rgba);
        var byHash = PsxLibrary.ExtractTextureByHash(data, TextureId, "final.psx");
        Assert.NotNull(byHash);
        Assert.Equal(preview.Value.Rgba, byHash.Value.Rgba);
        var output = Path.Combine(Path.GetTempPath(), "NsMultitool_FinalAlignment_" + Guid.NewGuid().ToString("N"));
        try
        {
            var result = PsxLibrary.ExtractTextures(data, "final.psx", output, false, false);
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(1, result.TexturesWritten);
            Assert.Single(Directory.GetFiles(output, "*.png"));
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }
        }
    }

    [Theory]
    [InlineData(16u, 1)]
    [InlineData(16u, 3)]
    [InlineData(256u, 1)]
    [InlineData(256u, 3)]
    public void FinalRecord_MissingPixelOrPartialAlignment_RemainsRejected(uint paletteSize, int length)
    {
        var data = CreateLibrary(paletteSize, length);
        Assert.Throws<InvalidDataException>(() => PsxLibrary.EnumerateTextures(data));
        Assert.Null(PsxLibrary.ExtractTextureAt(data, 0, "truncated.psx"));
        var output = Path.Combine(Path.GetTempPath(), "NsMultitool_TruncatedPsx_" + Guid.NewGuid().ToString("N"));
        try
        {
            Assert.False(PsxLibrary.ExtractTextures(data, "truncated.psx", output, false, false).Success);
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }
        }
    }

    [Theory]
    [InlineData(16u)]
    [InlineData(256u)]
    public void NonFinalRecord_WithoutAlignment_RemainsRejected(uint paletteSize)
    {
        var data = CreateLibrary(paletteSize, 2, 2);
        Assert.Throws<InvalidDataException>(() => PsxLibrary.EnumerateTextures(data));
        Assert.Null(PsxLibrary.ExtractTextureAt(data, 0, "nonfinal.psx"));
    }

    [Theory]
    [InlineData(16u)]
    [InlineData(256u)]
    public void DirectDecoder_WithoutExplicitFinalContext_RemainsStrict(uint paletteSize)
    {
        using var stream = new MemoryStream(new byte[2]);
        using var reader = new BinaryReader(stream);
        var header = new PsxTextureHeader { PalSize = paletteSize, TexId = TextureId, Width = 2, Height = 1 };
        var palettes = new List<PsxPalette> { new() { TexId = TextureId, ColorData = new ushort[paletteSize] } };
        var result = paletteSize == 16
            ? Ps1TextureDecoder.Extract4BitTexture(reader, header, palettes)
            : Ps1TextureDecoder.Extract8BitTexture(reader, header, palettes);
        Assert.Null(result);
    }

    [Fact]
    public void ImportedNgageBits_All116TexturesDecodeAndMissingFinalPixelStillFails()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Mobile corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var variant = catalog.RootElement.GetProperty("variants").EnumerateArray().Single(item =>
            item.GetProperty("status").GetString() == "imported" &&
            item.GetProperty("title").GetProperty("platform").GetString() == "N-Gage");
        var directory = Path.Combine(root, variant.GetProperty("outputPath").GetString()!);
        var package = Directory.GetFiles(directory, "game_data.dz", SearchOption.AllDirectories).Single();
        using var archive = ArchiveFileSystem.TryOpen(package);
        Assert.NotNull(archive);
        var data = archive.ReadEntry(archive.Entries.Single(entry =>
            entry.Name.Equals("bits.psx", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal("94a6b213471bd642fb2cb70e6d5119e7f808e533e9a89dbaf30ee5c9b5228fbd",
            Convert.ToHexStringLower(SHA256.HashData(data)));
        Assert.Equal(116, PsxLibrary.EnumerateTextures(data).Count);
        for (var index = 0; index < 116; index++)
        {
            Assert.NotNull(PsxLibrary.ExtractTextureAt(data, index, "bits.psx"));
        }

        Assert.Null(PsxLibrary.ExtractTextureAt(data[..^1], 115, "truncated-bits.psx"));
        Assert.Throws<InvalidDataException>(() => PsxLibrary.EnumerateTextures(data[..^1]));
    }

    private static byte[] CreateLibrary(uint paletteSize, int payloadLength, uint physicalCount = 1)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { 4, 0, 2, 0 });
        writer.Write(16u);
        writer.Write(0u); // objects
        writer.Write(0u); // meshes
        writer.Write(uint.MaxValue); // tagged chunks end
        writer.Write(1u); // logical texture names
        writer.Write(TextureId);
        foreach (var size in new uint[] { 16, 256 })
        {
            writer.Write(size == paletteSize ? 1u : 0u);
            if (size != paletteSize)
            {
                continue;
            }

            writer.Write(TextureId);
            for (var color = 0; color < size; color++)
            {
                writer.Write((ushort)0x001F);
            }
        }

        writer.Write(physicalCount);
        for (var i = 0; i < physicalCount; i++)
        {
            writer.Write(0u);
        }

        writer.Write(0u); // flags
        writer.Write(paletteSize);
        writer.Write(TextureId);
        writer.Write(0u); // logical name index
        writer.Write((ushort)2);
        writer.Write((ushort)1);
        writer.Write(new byte[payloadLength]);
        return stream.ToArray();
    }
}