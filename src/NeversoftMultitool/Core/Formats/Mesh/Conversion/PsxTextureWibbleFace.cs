// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Everything M3d_PreprocessWibblyTextures reads for one face of a tag-6 item: the item's velocities and
///     frequency, the four record corners' base texels and amplitude/phase bytes, and the face's texture-window
///     tile.
/// </summary>
/// <remarks>
///     Corner <c>k</c> sits in byte <c>k</c> of each packed word. The amplitude nibble of an axis the loader switched
///     off (<see cref="NeversoftMultitool.Core.Formats.Mesh.Psx.PsxTextureWibble.ZeroAmplitudes" />) is already
///     cleared, which draws the same as the engine skipping the sine for that axis. A triangle's record has a fourth
///     corner too, and the tile wrap reads it.
/// </remarks>
/// <param name="UVelocity">The item's U scroll velocity.</param>
/// <param name="VVelocity">The item's V scroll velocity.</param>
/// <param name="Frequency">The item's phase frequency.</param>
/// <param name="UBases">The four corners' base U texels.</param>
/// <param name="VBases">The four corners' base V texels.</param>
/// <param name="UWaves">The four corners' U amplitude (high nibble) and phase (low nibble).</param>
/// <param name="VWaves">The four corners' V amplitude (high nibble) and phase (low nibble).</param>
/// <param name="TileWidth">The texture window's width in texels, or 0 where the window does not wrap U (256 texels).</param>
/// <param name="TileHeight">The texture window's height in texels, or 0 where the window does not wrap V.</param>
internal readonly record struct PsxTextureWibbleFace(
    short UVelocity,
    short VVelocity,
    int Frequency,
    uint UBases,
    uint VBases,
    uint UWaves,
    uint VWaves,
    int TileWidth,
    int TileHeight)
{
    /// <summary>Reads one corner's byte from a packed word.</summary>
    /// <param name="packed">Four corners, corner 0 in the low byte.</param>
    /// <param name="corner">The corner, 0 to 3.</param>
    /// <returns>The corner's byte.</returns>
    internal static byte Corner(uint packed, int corner) => (byte)(packed >> (corner * 8));

    /// <summary>Packs four corner bytes, corner 0 in the low byte.</summary>
    /// <param name="corners">Exactly four bytes.</param>
    /// <returns>The packed word.</returns>
    internal static uint Pack(ReadOnlySpan<byte> corners)
    {
        if (corners.Length != 4)
        {
            throw new ArgumentException("A wibble face record has four corners.", nameof(corners));
        }

        return corners[0] | ((uint)corners[1] << 8) | ((uint)corners[2] << 16) | ((uint)corners[3] << 24);
    }
}
