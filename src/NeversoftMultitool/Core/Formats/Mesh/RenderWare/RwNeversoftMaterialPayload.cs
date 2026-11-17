namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Reads the existing Neversoft material blend fields without interpreting other plugin data.</summary>
internal static partial class RwNeversoftMaterialPayload
{
    /// <summary>Reads the two raw blend bytes from a complete minimum material declaration.</summary>
    /// <param name="payload">The bounded material-owned plugin payload, excluding its chunk header.</param>
    /// <param name="gsAlpha">The original GS ALPHA mode byte, or zero for an incomplete declaration.</param>
    /// <param name="gsAlphaFix">The original FIX byte, or zero for an incomplete declaration.</param>
    /// <returns>Whether at least the existing 44-byte material header is present.</returns>
    internal static bool TryReadAlpha(ReadOnlySpan<byte> payload, out byte gsAlpha, out byte gsAlphaFix)
    {
        gsAlpha = 0;
        gsAlphaFix = 0;
        if (payload.Length < 44)
        {
            return false;
        }

        gsAlpha = payload[37];
        gsAlphaFix = payload[41];
        return true;
    }

    /// <summary>Reads only the first complete material extension, retaining its last complete qualifying blend declaration.</summary>
    /// <param name="data">The borrowed source bytes.</param>
    /// <param name="offset">The first material child to inspect; nested texture and atomic children are not traversed.</param>
    /// <param name="endOffset">The enclosing material boundary, additionally limited by the physical input.</param>
    /// <param name="gsAlpha">The last complete raw mode byte, or zero when none was observed.</param>
    /// <param name="gsAlphaFix">The corresponding raw FIX byte, or zero when none was observed.</param>
    /// <remarks>Malformed child extents stop observation. A plugin cannot borrow bytes from its siblings or parent.</remarks>
    internal static void ReadFirstExtension(byte[] data, int offset, int endOffset,
        out byte gsAlpha, out byte gsAlphaFix)
    {
        gsAlpha = 0;
        gsAlphaFix = 0;
        var end = Math.Min(endOffset, data.Length);
        while (RwChunkReader.TryReadAnyChunk(data, ref offset, end, out var type, out var length))
        {
            if (length > end - (long)offset)
            {
                return;
            }

            var childEnd = offset + (int)length;
            if (type == RwChunkReader.RW_EXTENSION)
            {
                ReadExtension(data, offset, childEnd, out gsAlpha, out gsAlphaFix);
                return;
            }

            offset = childEnd;
        }
    }

    /// <summary>Preserves duplicate ordering inside one bounded extension and ignores unknown or short plugin payloads.</summary>
    /// <param name="data">The borrowed source bytes.</param>
    /// <param name="offset">The first plugin chunk header.</param>
    /// <param name="end">The verified extension boundary within the material and physical input.</param>
    /// <param name="gsAlpha">The last complete raw mode byte.</param>
    /// <param name="gsAlphaFix">The corresponding raw FIX byte.</param>
    private static void ReadExtension(byte[] data, int offset, int end, out byte gsAlpha, out byte gsAlphaFix)
    {
        gsAlpha = 0;
        gsAlphaFix = 0;
        while (RwChunkReader.TryReadAnyChunk(data, ref offset, end, out var type, out var length))
        {
            if (length > end - (long)offset)
            {
                return;
            }

            if (type == RwChunkReader.RW_NS_MATERIAL_PLG &&
                TryReadAlpha(data.AsSpan(offset, (int)length), out var alpha, out var fix))
            {
                gsAlpha = alpha;
                gsAlphaFix = fix;
            }

            offset += (int)length;
        }
    }
}
