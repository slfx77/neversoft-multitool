namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Shared byte-layout operations for the PSP's indexed GE textures.</summary>
internal static class PspGeTextureDecoder
{
    /// <summary>
    ///     GE storage uses fixed 16-byte by 8-row tiles, even for a short mip.
    ///     Its final tile can address bytes beyond rowBytes * logicalHeight.
    /// </summary>
    public static int SwizzledByteOffset(int xByte, int y, int rowBytes)
    {
        return checked(
            (y / 8 * (rowBytes / 16) + xByte / 16) * 128 + (y & 7) * 16 + (xByte & 15));
    }
}
