namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Observes geometry extensions while retaining only source-complete BinMesh topology.</summary>
internal static class RwGeometryBinMeshReader
{
    /// <summary>Reads every plugin without allowing a recognized BinMesh to erase another unsupported declaration.</summary>
    /// <param name="data">The borrowed complete DFF source.</param>
    /// <param name="offset">The extension payload start.</param>
    /// <param name="size">The exact declared extension extent.</param>
    /// <param name="binMesh">The first complete BinMesh; a duplicate never replaces it.</param>
    /// <returns>The first unsupported declaration, or null.</returns>
    internal static string? Read(byte[] data, int offset, uint size, ref RwBinMesh? binMesh)
    {
        if (offset < 0 || size > data.Length - (long)offset)
        {
            return "An incomplete DFF geometry extension retains the compatibility viewer.";
        }
        var end = offset + (int)size;
        string? reason = null;
        while (offset < end)
        {
            if (!RwChunkReader.TryReadAnyChunk(data, ref offset, end, out var type, out var length) ||
                length > end - (long)offset)
            {
                return reason ?? "An incomplete DFF geometry plugin retains the compatibility viewer.";
            }
            if (type == RwBinMeshParser.PluginId)
            {
                var parsed = RwBinMeshParser.TryParse(data.AsSpan(offset, (int)length), out var candidate, out var parseReason);
                reason ??= binMesh is not null ? "Multiple DFF BinMesh plugins retain the compatibility viewer." : parseReason;
                if (parsed && binMesh is null)
                {
                    binMesh = candidate;
                }
            }
            else
            {
                reason ??= $"DFF geometry plugin 0x{type:X8} requires the compatibility viewer.";
            }
            offset += (int)length;
        }
        return reason;
    }
}
