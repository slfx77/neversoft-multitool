// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     What the PS1 packet route animates on one corner: the pulse that rewrites its colour-table entry, the light an
///     engine-lit corner multiplies that entry by, and the wibble record of its face. It is carried as one tuple of
///     ten 32-bit words in the corner's surface-effect stream (<see cref="PsxPacketSurfaceEffects.Semantic" />).
/// </summary>
/// <remarks>
///     Words: 0 the one-based pulse channel in the low 16 bits, the lit flag at bit 16, the wibble flag at bit 17 and
///     the record slot at bits 24-25; 1-4 the face record's U bases, V bases, U waves and V waves, corner 0 in the low
///     byte; 5 the U velocity in the low and the V velocity in the high half; 6 the frequency; 7 the texture's width in
///     the low and height in the high half; 8 the light's red in the low and green in the high half; 9 its blue.
/// </remarks>
/// <param name="Channel">The one-based pulse channel, or 0 for a corner whose colour stays as stored.</param>
/// <param name="Light">The light an engine-lit pulsed corner multiplies its entry by, or null for an unlit corner.</param>
/// <param name="Wibble">The corner's face record, or null for a corner whose texture coordinate stays as stored.</param>
/// <param name="Slot">Which of the record's four corners this corner is.</param>
/// <param name="TextureWidth">The texture's width in texels, which maps a texel to a texture coordinate.</param>
/// <param name="TextureHeight">The texture's height in texels.</param>
internal readonly record struct PsxPacketSurfaceCorner(
    int Channel,
    (int R, int G, int B)? Light,
    PsxTextureWibbleFace? Wibble,
    int Slot,
    int TextureWidth,
    int TextureHeight)
{
    /// <summary>The 32-bit words of one corner's tuple.</summary>
    internal const int Components = 10;

    /// <summary>The bytes of one corner's tuple.</summary>
    internal const int ByteLength = Components * 4;

    private const uint ChannelMask = 0xFFFF;
    private const uint LitFlag = 1u << 16;
    private const uint WibbleFlag = 1u << 17;
    private const int SlotShift = 24;
    private const uint SlotMask = 3;

    /// <summary>Whether anything on the corner moves.</summary>
    internal bool Animates => Channel != 0 || Wibble is not null;

    /// <summary>Writes the corner's tuple.</summary>
    /// <param name="tuple">At least <see cref="ByteLength" /> bytes.</param>
    internal void Write(Span<byte> tuple)
    {
        tuple[..ByteLength].Clear();
        var head = ((uint)Channel & ChannelMask) | (Light is null ? 0 : LitFlag) | (Wibble is null ? 0 : WibbleFlag) |
                   (((uint)Slot & SlotMask) << SlotShift);
        WriteWord(tuple, 0, head);
        if (Wibble is { } face)
        {
            WriteWord(tuple, 1, face.UBases);
            WriteWord(tuple, 2, face.VBases);
            WriteWord(tuple, 3, face.UWaves);
            WriteWord(tuple, 4, face.VWaves);
            WriteWord(tuple, 5, (ushort)face.UVelocity | ((uint)(ushort)face.VVelocity << 16));
            WriteWord(tuple, 6, unchecked((uint)face.Frequency));
            WriteWord(tuple, 7, (ushort)TextureWidth | ((uint)(ushort)TextureHeight << 16));
        }

        if (Light is { } light)
        {
            WriteWord(tuple, 8, (ushort)light.R | ((uint)(ushort)light.G << 16));
            WriteWord(tuple, 9, (ushort)light.B);
        }
    }

    /// <summary>Reads a corner's tuple.</summary>
    /// <param name="tuple">At least <see cref="ByteLength" /> bytes.</param>
    /// <returns>The corner.</returns>
    internal static PsxPacketSurfaceCorner Read(ReadOnlySpan<byte> tuple)
    {
        var head = ReadWord(tuple, 0);
        (int R, int G, int B)? light = (head & LitFlag) == 0
            ? null
            : ((int)(ReadWord(tuple, 8) & 0xFFFF), (int)(ReadWord(tuple, 8) >> 16), (int)(ReadWord(tuple, 9) & 0xFFFF));
        var size = ReadWord(tuple, 7);
        var width = (int)(size & 0xFFFF);
        var height = (int)(size >> 16);
        PsxTextureWibbleFace? wibble = null;
        if ((head & WibbleFlag) != 0)
        {
            var velocities = ReadWord(tuple, 5);
            wibble = new PsxTextureWibbleFace(unchecked((short)(velocities & 0xFFFF)), unchecked((short)(velocities >> 16)),
                unchecked((int)ReadWord(tuple, 6)), ReadWord(tuple, 1), ReadWord(tuple, 2), ReadWord(tuple, 3),
                ReadWord(tuple, 4), PsxRestTextureWibble.TileSize(width), PsxRestTextureWibble.TileSize(height));
        }

        return new PsxPacketSurfaceCorner((int)(head & ChannelMask), light, wibble,
            (int)((head >> SlotShift) & SlotMask), width, height);
    }

    private static void WriteWord(Span<byte> tuple, int word, uint value) =>
        BinaryPrimitives.WriteUInt32LittleEndian(tuple[(word * 4)..], value);

    private static uint ReadWord(ReadOnlySpan<byte> tuple, int word) =>
        BinaryPrimitives.ReadUInt32LittleEndian(tuple[(word * 4)..]);
}
