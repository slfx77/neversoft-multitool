// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;

/// <summary>
///     Where the parts of a THPS4, Underground or Underground 2 model belong. A car's body and wheels are each stored around
///     their own origin, so that the game can turn them. Both files of a model (.geom and .mdl) have the same table of parts:
///     CHierarchyObject in the released source of Underground. Other models and levels have an empty one.
/// </summary>
internal sealed class Ps2ModelParts
{
    private const int RowSize = 80;
    private const int ParentOffset = 4;
    private const int ParentIndexOffset = 8;
    private const int BoneOffset = 10;
    private const int MatrixOffset = 16;

    private readonly Dictionary<int, Matrix4x4> _placesByBone = [];
    private readonly Dictionary<uint, Matrix4x4> _placesByName = [];

    private Ps2ModelParts()
    {
    }

    /// <summary>Reads the table that the start of a .geom file points to.</summary>
    /// <param name="file">The file.</param>
    /// <returns>The parts, or null when the model is stored in one piece.</returns>
    internal static Ps2ModelParts? ReadFromGeom(ReadOnlySpan<byte> file)
    {
        const int offsetField = 4;
        const int countField = 8;
        var offset = BinaryPrimitives.ReadInt32LittleEndian(file[offsetField..]);
        return offset >= 0 && offset < file.Length ? Read(file[offset..], BinaryPrimitives.ReadInt32LittleEndian(file[countField..])) : null;
    }

    /// <summary>Reads a table.</summary>
    /// <param name="table">The file from the first row on.</param>
    /// <param name="count">The number of rows.</param>
    /// <returns>The parts, or null when there are none or the bytes are not such a table.</returns>
    internal static Ps2ModelParts? Read(ReadOnlySpan<byte> table, int count)
    {
        if (count is < 1 or > sbyte.MaxValue || table.Length < count * RowSize)
        {
            return null;
        }

        var parts = new Ps2ModelParts();
        var names = new uint[count];
        var places = new Matrix4x4[count];
        for (var i = 0; i < count; i++)
        {
            var row = table.Slice(i * RowSize, RowSize);
            names[i] = BinaryPrimitives.ReadUInt32LittleEndian(row);
            places[i] = MemoryMarshal.Read<Matrix4x4>(row[MatrixOffset..]);
            var parent = BinaryPrimitives.ReadInt16LittleEndian(row[ParentIndexOffset..]);
            if (parent < -1 || parent >= i || !float.IsFinite(places[i].GetDeterminant()) ||
                BinaryPrimitives.ReadUInt32LittleEndian(row[ParentOffset..]) != (parent < 0 ? 0 : names[parent]))
            {
                return null;
            }

            if (parent >= 0)
            {
                places[i] *= places[parent];
            }

            if (!parts._placesByBone.TryAdd((sbyte)row[BoneOffset], places[i]) || !parts._placesByName.TryAdd(names[i], places[i]))
            {
                return null;
            }
        }

        return parts;
    }

    /// <summary>Finds the place of a part by the number that the nodes of a .geom file have.</summary>
    /// <param name="bone">The number.</param>
    /// <returns>Where its origin goes and how it is turned, or null for a surface that is stored in its place.</returns>
    internal Matrix4x4? FindByBone(int bone) => _placesByBone.TryGetValue(bone, out var place) ? place : null;

    /// <summary>Finds the place of a part by the checksum of its name, which the meshes of a .mdl file have.</summary>
    /// <param name="name">The checksum.</param>
    /// <returns>Where its origin goes and how it is turned, or null for a mesh that is stored in its place.</returns>
    internal Matrix4x4? FindByName(uint name) => _placesByName.TryGetValue(name, out var place) ? place : null;
}
