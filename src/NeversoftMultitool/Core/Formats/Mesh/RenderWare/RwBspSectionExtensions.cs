using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Reads optional draw and collision data inside the atomic sector that owns it.</summary>
internal static class RwBspSectionExtensions
{
    /// <summary>Ignores duplicate declarations independently for each kind and bounds every plugin to its owner.</summary>
    internal static (ushort[] CollisionFlags, RwBinMesh? BinMesh, RwBspSectorRenderInfo? RenderInfo,
        bool UsesDefaultMaterialPipeline) Read(
        byte[] data, int offset, int end, int triangleCount, int vertexCount)
    {
        ushort[] flags = [];
        RwBinMesh? binMesh = null;
        RwBspSectorRenderInfo? renderInfo = null;
        var sectorDeclarations = 0;
        var collisionDeclarations = 0;
        var meshDeclarations = 0;
        var materialEffectDeclarations = 0;
        var defaultPipeline = true;
        while (offset < end)
        {
            if (!TryReadChild(data, ref offset, end, out var child, out var next))
            {
                return ([], null, null, false);
            }
            if (child == RwChunkReader.RW_EXTENSION)
            {
                while (offset < next)
                {
                    if (!TryReadChild(data, ref offset, next, out var plugin, out var pluginEnd))
                    {
                        return ([], null, null, false);
                    }
                    var payload = data.AsSpan(offset, pluginEnd - offset);
                    if (plugin == 0x120)
                    {
                        // The original sector reader (27A790) installs an override only for a nonzero word.
                        defaultPipeline = ++materialEffectDeclarations == 1 && payload.Length == sizeof(uint) &&
                            BinaryPrimitives.ReadUInt32LittleEndian(payload) == 0;
                    }
                    else if (plugin == RwBinMeshParser.PluginId)
                    {
                        if (++meshDeclarations == 1)
                        {
                            RwBinMeshParser.TryParse(payload, out binMesh, out _);
                        }
                    }
                    else if (plugin == RwChunkReader.RW_NS_MATERIAL_PLG)
                    {
                        sectorDeclarations++;
                        var tailStart = sizeof(uint) + triangleCount * sizeof(ushort);
                        if (payload.Length >= tailStart && BinaryPrimitives.ReadUInt32LittleEndian(payload) == 6 &&
                            ++collisionDeclarations == 1)
                        {
                            flags = ReadCollisionFlags(payload[sizeof(uint)..], triangleCount);
                            renderInfo = RwBspSectorRenderInfo.Read(payload[tailStart..], vertexCount);
                        }
                    }
                    offset = pluginEnd;
                }
            }
            offset = next;
        }
        return (collisionDeclarations == 1 ? flags : [], meshDeclarations == 1 ? binMesh : null,
            sectorDeclarations == 1 ? renderInfo : null, defaultPipeline);
    }

    private static ushort[] ReadCollisionFlags(ReadOnlySpan<byte> payload, int count)
    {
        var flags = new ushort[count];
        for (var i = 0; i < flags.Length; i++)
        {
            flags[i] = BinaryPrimitives.ReadUInt16LittleEndian(payload[(i * sizeof(ushort))..]);
        }
        return flags;
    }

    private static bool TryReadChild(byte[] data, ref int offset, int end, out uint type, out int childEnd)
    {
        childEnd = 0;
        if (!RwChunkReader.TryReadAnyChunk(data, ref offset, end, out type, out var size) || size > end - (long)offset)
        {
            return false;
        }
        childEnd = offset + (int)size;
        return true;
    }
}
