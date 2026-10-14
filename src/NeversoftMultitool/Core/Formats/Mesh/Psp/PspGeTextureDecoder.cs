using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Shared byte-layout operations for the PSP's indexed GE textures.</summary>
internal static class PspGeTextureDecoder
{
    /// <summary>
    ///     GE storage uses fixed 16-byte by 8-row tiles, even for a short mip.
    ///     Its final tile can address bytes beyond rowBytes * logicalHeight.
    /// </summary>
    /// <param name="xByte">The validated byte column within the physical row pitch.</param>
    /// <param name="y">The validated logical image row.</param>
    /// <param name="rowBytes">The normalized physical pitch in bytes.</param>
    /// <returns>The source-relative byte offset in the mip's fixed tile layout.</returns>
    /// <exception cref="OverflowException">The calculated address exceeds a signed 32-bit integer.</exception>
    public static int SwizzledByteOffset(int xByte, int y, int rowBytes) =>
        PspGeTextureLayout.SwizzledByteOffset(xByte, y, rowBytes);
}
