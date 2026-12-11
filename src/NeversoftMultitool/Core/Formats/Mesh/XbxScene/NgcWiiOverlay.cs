// SPDX-License-Identifier: 0BSD
namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>The opaque five-stage GX program that mixes a UV1 layer into its UV0 base.</summary>
internal readonly record struct NgcWiiOverlay(
    uint BaseOrdinal, uint OverlayOrdinal, int BaseWidth, int BaseHeight, int OverlayWidth, int OverlayHeight,
    bool UsesSeparateOverlayAlpha)
{
    internal static bool TryRead(ReadOnlySpan<byte> program, ReadOnlySpan<byte> textures, uint baseOrdinal,
        uint overlayOrdinal, bool usesSeparateOverlayAlpha, out NgcWiiOverlay binding)
    {
        binding = default;
        Span<uint> bp = stackalloc uint[256];
        ReadOnlySpan<uint> orders = usesSeparateOverlayAlpha
            ? [0x040000, 0x04904A, 0x06D380]
            : [0x040041, 0x04A000, 0x06D380];
        // Both programs mix shaded texture colors by overlay coverage times raster alpha.
        // The second program puts the separate plane on the base; its final alpha cannot affect the opaque write.
        ReadOnlySpan<uint> tev = usesSeparateOverlayAlpha
            ? [0x18FAEF, 0x08F770, 0x18F80F, 0x089FF0, 0x58FAEF, 0x489FF4, 0x58F82F, 0x48E6F0, 0x08023F, 0x08FF80]
            : [0x18FAEF, 0x089FF4, 0x18F80F, 0x081FF0, 0x58FAEF, 0x48F770, 0x58F82F, 0x48F2F0, 0x08023F, 0x08FF80];
        ReadOnlySpan<uint> white = [0x8800FF, 0x8FF0FF, 0x8800FF, 0x8FF0FF];
        if (!NgcWiiGxProgram.ReadBlend(program, bp, 2) || bp[0] != 0x9012 || bp[0x40] != 0x17 ||
            bp[0x41] != 0x12C || bp[0xF3] != 0x360000 || bp[0x27] != 0x610202 ||
            !bp[0x28..0x2B].SequenceEqual(orders) || !bp[0xC0..0xCA].SequenceEqual(tev) ||
            !bp[0xE0..0xE4].SequenceEqual(white) || bp[0x10..0x20].ContainsAnyExcept(0u) ||
            bp[0xF6] != 0xC0 || bp[0xF7] != 0xD0 || bp[0xF8..0xFE].ContainsAnyExcept(uint.MaxValue))
        {
            return false;
        }

        ReadOnlySpan<byte> registers = usesSeparateOverlayAlpha
            ? [0x80, 0x84, 0x88, 0x8C, 0x90, 0x94, 0x30, 0x31,
               0x81, 0x85, 0x89, 0x8D, 0x91, 0x95, 0x32, 0x33, 0x82, 0x86, 0x8A, 0x8E, 0x92, 0x96, 0x40]
            : [0x80, 0x84, 0x88, 0x8C, 0x90, 0x94, 0x30, 0x31,
               0x81, 0x85, 0x89, 0x8D, 0x91, 0x95, 0x82, 0x86, 0x8A, 0x8E, 0x92, 0x96, 0x32, 0x33, 0x40];
        Span<uint> values = stackalloc uint[23];
        if (!NgcWiiGxProgram.ReadTextureRegisters(textures, registers, values))
        {
            return false;
        }

        // Mode0 B5 is repeat on both axes with linear texel filtering. Mode1 zero selects the only authored level.
        var overlayRegisters = usesSeparateOverlayAlpha ? 8 : 14;
        var separateRegisters = usesSeparateOverlayAlpha ? 16 : 8;
        var separateOwner = usesSeparateOverlayAlpha ? overlayRegisters : 0;
        var baseImage = values[2];
        var overlayImage = values[overlayRegisters + 2];
        if (values[0] != 0xB5 || values[1] != 0 || !values[..2].SequenceEqual(values.Slice(overlayRegisters, 2)) ||
            !values.Slice(separateOwner, 3).SequenceEqual(values.Slice(separateRegisters, 3)) ||
            (baseImage >> 20) != 6 || (overlayImage >> 20) != 6 ||
            !NgcWiiGxProgram.MatchesSize(baseImage, values[6], values[7]) ||
            !NgcWiiGxProgram.MatchesSize(overlayImage, values[overlayRegisters + 6], values[overlayRegisters + 7]) ||
            values[22] != bp[0x40])
        {
            return false;
        }

        binding = new NgcWiiOverlay(baseOrdinal, overlayOrdinal, (int)(baseImage & 0x3FF) + 1,
            (int)((baseImage >> 10) & 0x3FF) + 1, (int)(overlayImage & 0x3FF) + 1,
            (int)((overlayImage >> 10) & 0x3FF) + 1, usesSeparateOverlayAlpha);
        return true;
    }
}
