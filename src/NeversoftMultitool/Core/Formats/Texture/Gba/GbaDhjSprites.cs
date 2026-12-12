using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Texture.Gba;

/// <summary>
///     Downhill Jam's destructible street props — the sprites its courses place.
///
///     <para>A course's 16-byte placed-object record carries a type byte at
///     <c>+0x06</c>, and the engine switches on it: the dispatcher at THUMB
///     <c>0x0801BE60</c> reads <c>ldrb r0,[r7,#6]</c>, bounds it at 54 and jumps
///     through the 55-entry table at <see cref="DispatcherJumpTable" />. Each
///     handler is a short prologue that states two things and then calls the
///     resource resolver at <c>0x08004244</c>: <c>movs rX,#size</c> at its first
///     halfword, and <c>movs r0,#resource</c> at <c>+0x0C</c>. Both are read out
///     of the instruction stream here rather than tabled, so the binding is the
///     cartridge's own.</para>
///
///     <para><b>The frame stride is stated too.</b> After the resolver returns,
///     the handler does <c>ldrh r1,[r7,#8]</c>, arithmetic-shifts it down by two
///     and shifts it up by ten before adding it to the resolved pointer — 1,024
///     bytes per frame, which at a stated size of 32 is exactly one byte per
///     pixel. So a sheet is <see cref="FrameCount" /> frames of size x size 8bpp,
///     and the resource's length has to agree, which is the gate applied here.
///     Palette index 0 is the transparency key, as everywhere else in this cart.</para>
///
///     <para>The five sheets are a trash can, a traffic cone, a barricade, a fire
///     hydrant and a mailbox, each with the frames of its own destruction — the
///     recognition is the validation. The remaining object types load their art
///     from a pointer the level fills in at run time rather than from a numbered
///     resource, so they are not claimed here.</para>
/// </summary>
public static class GbaDhjSprites
{
    public const int DispatcherJumpTable = 0x0801BE94;
    public const int DispatcherEntries = 55;

    /// <summary>Halfword offset into a handler of its <c>movs r0,#resource</c>.</summary>
    public const int ResourceInstructionOffset = 0x0C;

    /// <summary>Frames per sheet: the handler's 1,024-byte frame stride over 32x32.</summary>
    public const int FrameCount = 4;

    /// <summary>The 256-colour palette resource these sprites index.</summary>
    public const int PaletteResource = 0x2C;

    private const uint RomBase = 0x08000000;
    private const int PaletteBytes = 512;
    private const int MovsImmediateMask = 0xF800;
    private const int MovsImmediateOpcode = 0x2000;
    private const int MovsR0Opcode = 0x2000;
    private const int MovsRegisterMask = 0x0700;

    /// <summary>One frame of one prop.</summary>
    public readonly record struct Sprite(
        int ObjectType, int ResourceIndex, int Frame, int Size, byte[] Rgba)
    {
        /// <summary>Named by the object type the engine draws it for.</summary>
        public string Name => $"dhj_object_{ObjectType:D2}_{Frame}";
    }

    /// <summary>Every prop frame the dispatcher binds to a numbered resource.</summary>
    public static List<Sprite> Read(ReadOnlySpan<byte> rom)
    {
        var sprites = new List<Sprite>();
        var resources = GbaDhjResources.Read(rom);
        if (resources.Count <= PaletteResource)
            return sprites;

        var paletteRecord = resources[PaletteResource];
        if (paletteRecord.Kind != GbaDhjResources.RawKind || paletteRecord.Size < PaletteBytes)
            return sprites;

        var palette = new ushort[PaletteBytes / 2];
        for (var i = 0; i < palette.Length; i++)
        {
            palette[i] = BinaryPrimitives.ReadUInt16LittleEndian(
                rom.Slice(paletteRecord.DataOffset + i * 2, 2));
        }

        var table = DispatcherJumpTable - (int)RomBase;
        if (table < 0 || table + DispatcherEntries * 4 > rom.Length)
            return sprites;

        for (var type = 0; type < DispatcherEntries; type++)
        {
            var handler = BinaryPrimitives.ReadUInt32LittleEndian(rom.Slice(table + type * 4, 4));
            // The dispatcher enters a handler with `mov pc, r0`, not `bx`, so the
            // table holds plain addresses and never sets the Thumb bit.
            if (handler < RomBase || handler - RomBase >= (uint)rom.Length)
                continue;
            var at = (int)(handler - RomBase) & ~1;
            if (at < 0 || at + ResourceInstructionOffset + 2 > rom.Length)
                continue;

            // movs rX,#size then, three instructions later, movs r0,#resource.
            var sizeWord = BinaryPrimitives.ReadUInt16LittleEndian(rom.Slice(at, 2));
            var resourceWord = BinaryPrimitives.ReadUInt16LittleEndian(
                rom.Slice(at + ResourceInstructionOffset, 2));
            if ((sizeWord & MovsImmediateMask) != MovsImmediateOpcode
                || (resourceWord & (MovsImmediateMask | MovsRegisterMask)) != MovsR0Opcode)
            {
                continue;
            }

            var size = sizeWord & 0xFF;
            var index = resourceWord & 0xFF;
            if (size <= 0 || index >= resources.Count)
                continue;

            var record = resources[index];
            if (record.Kind != GbaDhjResources.RawKind || record.Size != FrameCount * size * size)
                continue;

            for (var frame = 0; frame < FrameCount; frame++)
            {
                var pixels = rom.Slice(record.DataOffset + frame * size * size, size * size);
                sprites.Add(new Sprite(type, index, frame, size, ToRgba(pixels, palette)));
            }
        }

        return sprites;
    }

    private static byte[] ToRgba(ReadOnlySpan<byte> pixels, ushort[] palette)
    {
        var rgba = new byte[pixels.Length * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            var index = pixels[i];
            if (index == 0)
                continue;
            var (r, g, b) = GbaDhjSkin.ToRgb(palette[index]);
            rgba[i * 4] = r;
            rgba[i * 4 + 1] = g;
            rgba[i * 4 + 2] = b;
            rgba[i * 4 + 3] = 255;
        }

        return rgba;
    }
}
