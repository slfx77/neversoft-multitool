// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Source-local triangle strips from a selected Remix level object's original GE sublist.</summary>
internal sealed class PspLevelObjectDraws
{
    private const int Stride = 12;
    private const uint Missing = uint.MaxValue;
    private static readonly byte[] MaterialRegisters =
        [0x1D, 0x21, 0x47, 0x48, 0x49, 0x4A, 0x4B, 0xB0, 0xC2, 0xC3, 0xC4, 0xC6, 0xC7, 0xCF, 0xDB];

    // Static RET index is exactly the existing level MaterialDescriptor index. One resource
    // may have several UV, alpha, filter and culling states, so the pointer only narrows the search.
    private readonly Dictionary<uint, List<(int Index, uint[] State)>> _materials = [];
    private readonly ReadOnlyMemory<byte> _commands;
    private readonly ReadOnlyMemory<byte> _vertices;

    internal PspLevelObjectDraws(ReadOnlySpan<byte> staticCommands, ReadOnlyMemory<byte> drawCommands,
        ReadOnlyMemory<byte> objectVertices)
    {
        if (staticCommands.Length % 4 != 0 || drawCommands.Length % 4 != 0 || objectVertices.Length % Stride != 0)
            throw new InvalidDataException("Misaligned PSP object or material stream.");
        _commands = drawCommands;
        _vertices = objectVertices;
        var state = NewState();
        var index = 0;
        for (var offset = 0; offset < staticCommands.Length; offset += 4)
        {
            var word = BinaryPrimitives.ReadUInt32LittleEndian(staticCommands[offset..]);
            var op = (byte)(word >> 24);
            if (op != 0x0B)
            {
                state[op] = word & 0xFFFFFF;
                continue;
            }
            if (!_materials.TryGetValue(state[0xA0], out var choices))
                _materials.Add(state[0xA0], choices = []);
            choices.Add((index++, (uint[])state.Clone()));
        }
    }

    internal readonly record struct Strip(int MaterialIndex, int VertexByteOffset, int VertexCount);

    internal List<XbxSector> ReadSectors(ReadOnlySpan<byte> records, ReadOnlySpan<byte> checksums,
        ReadOnlySpan<byte> boxChecksums, ReadOnlySpan<byte> visibility,
        IReadOnlyDictionary<uint, PspRemixLevelNodes.Placement> placements,
        Func<Strip, (uint MaterialChecksum, XbxVertex[] Vertices)> decode)
    {
        if (records.Length % 64 != 0 || checksums.Length != records.Length / 64 * 4 ||
            boxChecksums.Length % 4 != 0 || visibility.Length < boxChecksums.Length / 4)
            throw new InvalidDataException("Invalid PSP object lookup dimensions.");
        var result = new List<XbxSector>();
        var seen = new HashSet<uint>();
        for (var i = 0; i < records.Length / 64; i++)
        {
            var checksum = BinaryPrimitives.ReadUInt32LittleEndian(checksums[(i * 4)..]);
            if (!placements.TryGetValue(checksum, out var placement)) continue;
            if (!seen.Add(checksum)) throw new InvalidDataException($"Ambiguous PSP object checksum 0x{checksum:X8}.");
            var record = records.Slice(i * 64, 64);
            var box = BinaryPrimitives.ReadInt16LittleEndian(record[0x3C..]);
            if ((uint)box >= (uint)(boxChecksums.Length / 4)) continue;
            if (visibility[box] != 0) continue;
            List<Strip> strips;
            try { strips = ReadStrips(record, checksum, boxChecksums); }
            catch (InvalidDataException) { continue; } // Unsupported packets omit this prop alone.
            var meshes = new List<XbxMesh>();
            var accumulator = new PspLevelFile.MeshAccumulator(meshes);
            foreach (var strip in strips)
            {
                var (material, vertices) = decode(strip);
                accumulator.AddStrip(material, vertices);
            }
            accumulator.Finish();
            if (meshes.Count == 0) continue;
            var min = meshes.Select(mesh => mesh.BboxMin).Aggregate(Vector3.Min);
            var max = meshes.Select(mesh => mesh.BboxMax).Aggregate(Vector3.Max);
            var center = (min + max) * 0.5f;
            result.Add(new XbxSector
            {
                Checksum = checksum,
                Name = placement.SourceName ?? $"object_{checksum:X8}",
                RigidTransform = placement.LocalToWorld,
                BoneIndex = -1,
                Flags = 3,
                BboxMin = min,
                BboxMax = max,
                BsphereCenter = center,
                BsphereRadius = meshes.SelectMany(mesh => mesh.Vertices).Max(v => Vector3.Distance(center, v.Position)),
                Meshes = meshes.ToArray()
            });
        }
        return result;
    }

    /// <summary>Reads the local triangle strips submitted by one source record.</summary>
    internal List<Strip> ReadStrips(ReadOnlySpan<byte> record, uint checksum, ReadOnlySpan<byte> boxChecksums)
    {
        if (record.Length != 64 || boxChecksums.Length % 4 != 0)
            throw new InvalidDataException("Invalid PSP object record or box lookup.");
        var command = BinaryPrimitives.ReadUInt32LittleEndian(record[0x34..]);
        var firstVertex = BinaryPrimitives.ReadUInt32LittleEndian(record[0x38..]);
        var box = BinaryPrimitives.ReadInt16LittleEndian(record[0x3C..]);
        if ((uint)box >= (uint)(boxChecksums.Length / 4) ||
            BinaryPrimitives.ReadUInt32LittleEndian(boxChecksums[(box * 4)..]) != checksum ||
            command >= _commands.Length / 4 || firstVertex >= _vertices.Length / Stride)
            throw new InvalidDataException("PSP object box identity or draw stream offset is invalid.");

        var vertexOffset = (int)firstVertex * Stride;
        var result = new List<Strip>();
        var state = NewState();
        var material = -1;
        var commands = _commands.Span;
        for (var offset = (int)command * 4; offset < commands.Length; offset += 4)
        {
            var word = BinaryPrimitives.ReadUInt32LittleEndian(commands[offset..]);
            var op = (byte)(word >> 24);
            var argument = word & 0xFFFFFF;
            switch (op)
            {
                case 0x0B when argument == 0 && result.Count > 0:
                    return result;
                case 0x04:
                    var count = (int)(argument & 0xFFFF);
                    if ((argument >> 16) != 4 || count < 3 || (long)vertexOffset + (long)count * Stride > _vertices.Length)
                        throw new InvalidDataException("Unsupported PSP object draw or truncated fixed vertex data.");
                    if (material < 0) material = FindMaterial(state);
                    result.Add(new Strip(material, vertexOffset, count));
                    vertexOffset += count * Stride;
                    break;
                case 0x1D or 0x21 or 0x47 or 0x48 or 0x49 or 0x4A or 0x4B or
                    >= 0xA0 and <= 0xA3 or >= 0xA8 and <= 0xAB or 0xB0 or >= 0xB8 and <= 0xBB or
                    0xC2 or 0xC3 or 0xC4 or 0xC6 or 0xC7 or 0xCB or 0xCF or 0xD0 or 0xDB or 0xDF:
                    state[op] = argument;
                    material = -1;
                    break;
                default:
                    throw new InvalidDataException($"Unsupported PSP object GE command 0x{op:X2}.");
            }
        }
        throw new InvalidDataException("PSP object draw list has no terminating RET.");
    }

    internal ReadOnlySpan<byte> VertexData(Strip strip) =>
        _vertices.Span.Slice(strip.VertexByteOffset, checked(strip.VertexCount * Stride));

    private int FindMaterial(uint[] state)
    {
        if (_materials.TryGetValue(state[0xA0], out var choices))
            foreach (var choice in choices)
                if (MatchesStaticMaterial(state, choice.State)) return choice.Index;

        throw new InvalidDataException("PSP object draw has no matching prepared static texture and material.");
    }

    private static bool MatchesStaticMaterial(uint[] state, uint[] other)
    {
        if (state[0xC2] is Missing || state[0xC3] is not (4 or 5) || state[0xC2] >> 16 > 3 ||
            (state[0xC2] & 0xFFFF) != 1 || state[0x1D] > 1 || state[0x21] > 1)
            return false;
        foreach (var op in MaterialRegisters)
            if (state[op] == Missing || state[op] != other[op]) return false;

        // The original active mip range governs which inherited pointer/size slots matter.
        for (var i = 0; i <= (state[0xC2] >> 16); i++)
        {
            if (state[0xA0 + i] == Missing || state[0xA8 + i] == Missing || state[0xB8 + i] == Missing ||
                state[0xA0 + i] != other[0xA0 + i] || state[0xA8 + i] != other[0xA8 + i] ||
                state[0xB8 + i] != other[0xB8 + i]) return false;
        }
        return state[0x21] == 0 || (state[0xDF] == 0x32 && other[0xDF] == state[0xDF]);
    }

    private static uint[] NewState()
    {
        var registers = new uint[256];
        Array.Fill(registers, Missing);
        return registers;
    }
}
