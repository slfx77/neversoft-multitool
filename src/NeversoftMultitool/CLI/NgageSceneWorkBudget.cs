using System.Buffers.Binary;

namespace NeversoftMultitool.CLI;

/// <summary>Conservative work preflight for the explicit, bounded N-Gage scene command.</summary>
internal static class NgageSceneWorkBudget
{
    internal const long MaximumWork = 2_000_000;

    // Read only bounded v4 tables, before PsxMeshFile can allocate or repeatedly
    // decode aliased mesh pointers. Counts include invisible faces and all LODs.
    internal static Counts Inspect(byte[] data, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (data.Length < 16 || U32(0) != 0x00020004)
        {
            throw new InvalidDataException("Expected the supplied N-Gage v4 PSX profile");
        }

        var objects = U32(8);
        if (objects > 4096 || 16L + 36L * objects > data.Length)
        {
            throw new InvalidDataException("N-Gage PSX object table budget exceeded");
        }

        var table = 12 + (int)objects * 36;
        var meshes = U32(table);
        if (meshes > 4096 || table + 4L + 4L * meshes > data.Length)
        {
            throw new InvalidDataException("N-Gage PSX mesh table budget exceeded");
        }

        var costs = new long[(int)meshes];
        long source = objects;
        for (var i = 0; i < costs.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var pointer = U32(table + 4 + i * 4);
            if (pointer > data.Length - 28L)
            {
                throw new InvalidDataException("N-Gage PSX mesh header is outside its member");
            }

            var at = (int)pointer;
            var vertices = U16(at + 2);
            var normals = U16(at + 4);
            var faces = U16(at + 6);
            if (at + 28L + 8L * (vertices + normals) > data.Length)
            {
                throw new InvalidDataException("N-Gage PSX vertex/normal table is truncated");
            }
            // Every source polygon can produce two triangles. Count each
            // pointer, including duplicate pointers, because the parser does.
            costs[i] = vertices + normals + 2L * faces;
            source += costs[i];
            Reject(source);
        }

        long placed = 0;
        long maximumObject = 0;
        for (var i = 0; i < objects; i++)
        {
            token.ThrowIfCancellationRequested();
            var mesh = U16(12 + i * 36 + 22);
            if (mesh >= costs.Length)
            {
                throw new InvalidDataException("N-Gage PSX object references an absent mesh");
            }

            placed += costs[mesh];
            maximumObject = Math.Max(maximumObject, costs[mesh]);
            Reject(placed);
        }

        return new Counts((int)objects, source, placed, maximumObject);

        uint U32(int offset)
        {
            return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset, 4));
        }

        ushort U16(int offset)
        {
            return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
        }
    }

    internal static long CheckScene(Counts geometry, Counts? bank, Counts? items, long maximumTrafficWork,
        int triggerNodes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (triggerNodes < 0 || maximumTrafficWork < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(triggerNodes));
        }
        // Each TRG node adds at most one bank overlay, one pickup, and one
        // complete traffic super. Charge all three even for hidden/non-spawned
        // nodes. Every stored bank object may substitute an items object.
        // This upper bound avoids running placement resolution to find its size.
        var work = checked(geometry.PlacedWork + (bank?.PlacedWork ?? 0)
                                               + (bank?.ObjectCount ?? 0) * (items?.MaximumObjectWork ?? 0)
                                               + triggerNodes * ((bank?.MaximumObjectWork ?? 0) +
                                                                 (items?.MaximumObjectWork ?? 0) + maximumTrafficWork));
        Reject(work);
        return work;
    }

    internal static void Reject(long work)
    {
        if (work > MaximumWork)
        {
            throw new InvalidDataException(
                "N-Gage pre-expansion work budget exceeds two million vertex/normal/triangle operations");
        }
    }

    internal sealed record Counts(int ObjectCount, long SourceWork, long PlacedWork, long MaximumObjectWork);
}
