namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Observes geometry extensions while retaining only source-complete BinMesh topology.</summary>
internal static class RwGeometryBinMeshReader
{
    /// <summary>Reads every plugin without allowing a recognized BinMesh to erase another unsupported declaration.</summary>
    /// <param name="data">The borrowed complete DFF source.</param>
    /// <param name="offset">The extension payload start.</param>
    /// <param name="size">The exact declared extension extent.</param>
    /// <param name="binMesh">The first complete BinMesh; a duplicate never replaces it.</param>
    /// <param name="neversoft">The first complete AF02 declaration; standalone reading never applies its merge mask.</param>
    /// <returns>The first unsupported declaration, or null.</returns>
    internal static string? Read(byte[] data, int offset, uint size, ref RwBinMesh? binMesh,
        ref RwNeversoftGeometryData? neversoft)
    {
        if (offset < 0 || size > data.Length - (long)offset)
        {
            return "An incomplete DFF geometry extension retains the compatibility viewer.";
        }
        var end = offset + (int)size;
        string? reason = null;
        var seen = new HashSet<uint>();
        while (offset < end)
        {
            if (!RwChunkReader.TryReadAnyChunk(data, ref offset, end, out var type, out var length) ||
                length > end - (long)offset)
            {
                return reason ?? "An incomplete DFF geometry plugin retains the compatibility viewer.";
            }
            if (!seen.Add(type))
            {
                reason ??= "Duplicate DFF geometry plugins retain the compatibility viewer.";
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
            else if (type == RwNeversoftGeometryReader.PluginId)
            {
                var library = BitConverter.ToUInt32(data, offset - 4);
                var parsed = RwNeversoftGeometryReader.TryRead(data.AsSpan(offset, (int)length), library,
                    out var candidate, out var parseReason);
                reason ??= neversoft is not null ? "Multiple DFF AF02 plugins retain the compatibility viewer." : parseReason;
                if (parsed && neversoft is null)
                {
                    neversoft = candidate;
                }
            }
            else if (type != 0x105 || length != 4 || BitConverter.ToUInt32(data, offset - 4) != 0x310 ||
                BitConverter.ToUInt32(data, offset) != 0)
            {
                reason ??= $"DFF geometry plugin 0x{type:X8} requires the compatibility viewer.";
            }
            offset += (int)length;
        }
        return reason;
    }
}
