// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps1;
using NeversoftMultitool.Core.Formats.Texture.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class ThpsPsxDeck
{
    internal static MeshChecksumTextureResolver Bind(byte[] modelData, PsxMeshFile model,
        AssetSource source, ThpsPsxRoster.Entry skater, MeshChecksumTextureResolver original)
    {
        var textures = PsxLibraryLookup.EnumerateTextures(modelData);
        var (selectedHash, target) = skater.Game == ThpsPsxRoster.Release.Thps1
            ? FindThps1Deck(model, textures, skater)
            : FindBoardSurface(modelData, model, source, skater, textures);
        if (target is not { PalSize: 256, Width: 32, Height: 64 })
            throw new InvalidDataException($"The original indexed deck surface is unavailable for {skater.Name}.");
        var bitmap = source is MeshThumbnailIdentitySource observer
            ? observer.ReadStockDeck(skater) : ThpsPsxInstall.ReadStockDeck(source, skater);
        if (bitmap is null)
            throw new InvalidDataException($"Missing deck artwork {skater.DefaultDeckTexture} for {skater.Name}.");
        var rgba = ReadPaletteBitmap(bitmap, target.Width, target.Height);
        var png = ImageWriter.WritePngToMemory(target.Width, target.Height, rgba);
        return hash => hash == selectedHash ? png : original(hash);
    }

    // The THPS1 board upload uses the texture checksum stored in the outfit record itself.
    private static (uint, PsxTextureHeader?) FindThps1Deck(PsxMeshFile model,
        List<(PsxTextureHeader Header, uint NameHash)> textures, ThpsPsxRoster.Entry skater)
    {
        if (skater.DeckTextureChecksum is not { } hash ||
            !model.Meshes.Any(mesh => mesh.Faces.Any(face => face.IsTextured && face.TextureHash == hash)))
            throw new InvalidDataException($"The original deck texture is missing from {skater.GameplayFile}.");
        var matches = textures.Where(texture => texture.NameHash == hash).ToArray();
        return (hash, matches.Length == 1 ? matches[0].Header : null);
    }

    private static (uint, PsxTextureHeader?) FindBoardSurface(byte[] modelData, PsxMeshFile model,
        AssetSource source, ThpsPsxRoster.Entry skater, List<(PsxTextureHeader Header, uint NameHash)> textures)
    {
        var partName = Path.ChangeExtension(skater.GameplayFile, ".psh");
        var partData = source.TryReadRelativeCompanion(partName);
        var parts = partData is null ? null : PshFile.Parse(partData);
        var boards = parts?.Bones.Where(b => b.Name.EndsWith("_board", StringComparison.Ordinal)).ToArray();
        if (boards is not { Length: 1 } || (uint)boards[0].Index >= model.Objects.Count ||
            model.Objects[boards[0].Index].MeshIndex >= model.Meshes.Count)
            throw new InvalidDataException($"Cannot identify {skater.Name}'s original board part in {partName}.");

        // playsel.bin selects the board texture with the most distinct palette indices, keeping
        // the first tie (THPS2 +0x5CAC; THPS3 +0x53A0..53D8 and SLUS_014.19 at 0x8006A6E8).
        var board = model.Meshes[model.Objects[boards[0].Index].MeshIndex];
        uint selectedHash = 0;
        PsxTextureHeader? target = null;
        var highest = 0;
        foreach (var hash in board.Faces.Where(f => f.IsTextured).Select(f => f.TextureHash).Distinct())
        {
            var matches = textures.Where(t => t.NameHash == hash).ToArray();
            if (matches.Length != 1)
                throw new InvalidDataException($"Cannot identify board texture {hash:X8} in {skater.GameplayFile}.");
            var header = matches[0].Header;
            var used = CountUsedIndices(modelData, header);
            if (used <= highest) continue;
            highest = used;
            selectedHash = hash;
            target = header;
        }

        return (selectedHash, target);
    }

    private static int CountUsedIndices(ReadOnlySpan<byte> data, PsxTextureHeader header)
    {
        if (header.PalSize is not (16 or 256) || header.Width is <= 0 or > 256 ||
            header.Height is <= 0 or > 256)
            throw new InvalidDataException("Unsupported PS1 board texture dimensions or palette.");
        var fourBit = header.PalSize == 16;
        var stride = fourBit ? ((header.Width + 3) & ~3) / 2 : (header.Width + 1) & ~1;
        var size = stride * header.Height;
        if (header.TextureOffset < 0 || header.TextureOffset > data.Length - size)
            throw new InvalidDataException("The PS1 board texture indices are truncated.");
        var indices = data.Slice((int)header.TextureOffset, size);
        Span<byte> seen = stackalloc byte[256];
        seen.Clear();
        for (var y = 0; y < header.Height; y++)
        for (var x = 0; x < header.Width; x++)
        {
            var index = fourBit ? (indices[y * stride + x / 2] >> (4 * (x & 1))) & 15 : indices[y * stride + x];
            seen[index] = 1;
        }
        return seen.Count((byte)1);
    }

    // 0x80039768 uploads a BGR555 CLUT and reverses the bottom-up bitmap rows.
    // A magenta key becomes zero. Quantized black becomes 0x8000, carrying PS1 STP.
    internal static byte[] ReadPaletteBitmap(ReadOnlySpan<byte> bmp, int width, int height)
    {
        const int paletteStart = 54;
        if (width != 32 || height != 64 || bmp.Length < paletteStart || !bmp.StartsWith("BM"u8) ||
            Word(bmp, 14) != 40 || Word(bmp, 18) != width || Word(bmp, 22) != height ||
            Word(bmp, 26) != 0x00080001 || Word(bmp, 30) != 0)
            throw new InvalidDataException("Expected the original 32×64 uncompressed 8-bit PS1 deck bitmap.");
        var colors = Word(bmp, 46);
        if (colors == 0) colors = 256;
        if (colors is < 1 or > 256)
            throw new InvalidDataException("Invalid PS1 deck bitmap palette length.");
        var pixelStart = paletteStart + (int)colors * 4;
        if (Word(bmp, 10) != pixelStart || pixelStart + width * height > bmp.Length)
            throw new InvalidDataException("The PS1 deck bitmap palette or pixels are truncated.");

        var palette = new byte[colors * 4];
        for (var i = 0; i < colors; i++)
        {
            var entry = bmp.Slice(paletteStart + 4 * i, 3);
            var color = palette.AsSpan(4 * i, 4);
            if (entry[0] >= 248 && entry[1] == 0 && entry[2] >= 248) continue;
            var word = (ushort)(((entry[0] >> 3) << 10) | ((entry[1] >> 3) << 5) | (entry[2] >> 3));
            ColorHelpers.Ps1To32Bpp(word, color, treatMagentaAsTransparent: false);
            color[3] = word == 0 ? Ps1TextureDecoder.RuntimeSemiTransparencyAlpha : Ps1TextureDecoder.RuntimeOpaqueAlpha;
        }
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var index = bmp[pixelStart + (height - y - 1) * width + x];
            if (index >= colors) throw new InvalidDataException("A PS1 deck bitmap index exceeds its palette.");
            palette.AsSpan(index * 4, 4).CopyTo(pixels.AsSpan((y * width + x) * 4, 4));
        }
        return pixels;
    }

    private static uint Word(ReadOnlySpan<byte> data, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
