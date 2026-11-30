// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Applies the selected Remix board artwork to the GE draws addressed by its resource controls.</summary>
internal static class PspRemixSkaterBoardArt
{
    internal static PspGeMeshFile Read(byte[] boardSkin, Thug2XbxSkaterRecipe recipe, Func<string, byte[]> readImage,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (recipe.Deck is null && recipe.Grip is null)
        {
            return PspGeMeshFile.Parse(boardSkin);
        }

        if (boardSkin.Length < 0x60 || Word(boardSkin, 0) != PspGeMeshFile.Magic)
        {
            throw new InvalidDataException("The Remix board replacement requires a standalone PSP skin.");
        }
        var controls = Section(boardSkin, 0x08);
        var controlsEnd = Section(boardSkin, 0x14);
        var list = Section(boardSkin, 0x2C);
        var listSize = Word(boardSkin, 0x30);
        if (controls < 0x60 || controlsEnd < controls || controlsEnd > list || listSize > boardSkin.Length - list ||
            (controls & 15) != 0 || (controlsEnd & 15) != 0 || (listSize & 3) != 0)
        {
            throw new InvalidDataException("The Remix board resource controls or display-list bounds are invalid.");
        }
        var draws = new Dictionary<int, PspGeDrawTexture>();
        foreach (var artwork in new[] { recipe.Deck, recipe.Grip })
        {
            if (artwork is null) continue;
            var key = QbChecksum.HashLower(artwork.ReplaceTexture);
            var targets = new List<int>();
            // The original model loader writes the external resource pointer at +12 of matching type-4 controls.
            // The stub at its GE address returns to the submitter, which runs the following type-2 draw list.
            for (var control = controls; control < controlsEnd; control += 16)
            {
                token.ThrowIfCancellationRequested();
                var tag = Word(boardSkin, control);
                if ((byte)tag != 4 || Word(boardSkin, control + 4) != key) continue;
                var stub = (int)(tag >> 8);
                if (control + 16 >= controlsEnd || Word(boardSkin, control + 12) != 0 ||
                    stub > (long)listSize - 8 || (stub & 3) != 0 ||
                    Word(boardSkin, list + stub) != 0x10000000 || Word(boardSkin, list + stub + 4) != 0x0B000000 ||
                    Word(boardSkin, control + 16) != ((uint)(stub + 8) << 8 | 2u))
                {
                    throw new InvalidDataException($"Unsupported PSP board replacement control for '{artwork.ReplaceTexture}'.");
                }
                var nextTag = control + 32 < controlsEnd ? Word(boardSkin, control + 32) : 0;
                var limit = nextTag != 0 ? (int)(nextTag >> 8) : (int)listSize;
                var pc = stub + 8;
                if (limit <= pc || limit > listSize || (limit & 3) != 0)
                {
                    throw new InvalidDataException("Invalid PSP board draw-list boundary.");
                }
                var before = targets.Count;
                for (; pc < limit; pc += 4)
                {
                    var command = Word(boardSkin, list + pc);
                    if (command == 0x0B000000) break;
                    if ((command >> 24) == 4 && (command & 0xFFFF) != 0) targets.Add(pc);
                }
                if (pc == limit || before == targets.Count)
                {
                    throw new InvalidDataException($"The board replacement for '{artwork.ReplaceTexture}' has no complete draw list.");
                }
            }
            if (targets.Count == 0)
            {
                throw new InvalidDataException($"The PSP board has no draw control for '{artwork.ReplaceTexture}'.");
            }
            var path = PspRemixSkaterSelection.ImagePath(artwork.Image);
            token.ThrowIfCancellationRequested();
            var replacement = DecodeImage(readImage(path), path);
            foreach (var target in targets)
            {
                if (!draws.TryAdd(target, replacement))
                {
                    throw new InvalidDataException("Remix board artwork claims overlapping PSP draw lists.");
                }
            }
        }
        token.ThrowIfCancellationRequested();
        return PspGeMeshFile.Parse(boardSkin, draws);
    }

    private static PspGeDrawTexture DecodeImage(byte[] data, string path)
    {
        if (data.Length < 32 || Word(data, 4) != PspImgFile.PspBuildWord ||
            PspImgFile.Parse(data) is not { Success: true, Textures: [{ Pixels: { } pixels } image] } ||
            Word(data, 8) > 9 || Word(data, 12) > 9 || image.Width != 1 << (int)Word(data, 8) ||
            image.Height != 1 << (int)Word(data, 12))
        {
            throw new InvalidDataException($"'{path}' is not a complete, power-of-two Remix board image.");
        }
        var format = image.Psm switch
        {
            0x14 => 4, // GE T4
            0x13 => 5, // GE T8
            0x00 => 3, // GE 8888
            _ => throw new InvalidDataException($"Unsupported PSP board image format in '{path}'.")
        };
        var mip = new PspGeMeshTextureMip(image.Width, image.Height, pixels);
        // The Remix external IMG submitter writes TEXMODE with maxMip zero, then sets these UV coefficients.
        return new PspGeDrawTexture(mip, format, Word(data, 24) == 0 ? 0u : 1u, new Vector4(128, -128, -128, 129));
    }

    private static int Section(byte[] data, int headerOffset)
    {
        var offset = Word(data, headerOffset);
        return offset <= data.Length ? (int)offset : throw new InvalidDataException("Invalid PSP skin section offset.");
    }

    private static uint Word(byte[] data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
}
