using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>
///     A gameplay entity's authored model set, position and optional rotation.
/// </summary>
/// <param name="ModelName">The model set's authored name — <c>skate_s</c>, <c>trashcan</c>.</param>
/// <param name="Position">World position, in the same space as the level's geometry.</param>
/// <param name="RotationDegrees">
///     The record's optional rotation in degrees. The Sk8land pickup and NPC
///     constructors apply tag 16 around the source Z axis.
/// </param>
public sealed record NdsEntityPlacement(
    string ModelName,
    uint SetId,
    Vector3 Position,
    float? RotationDegrees)
{
    internal NdsSk8landPlacement? Sk8land { get; init; }
    internal NdsDownhillJamBarrelPlacement? DownhillJamBarrel { get; init; }
}

/// <summary>Verbatim Sk8land constructor inputs, before conversion to display units.</summary>
internal readonly record struct NdsSk8landPlacement(int Type, int X, int Y, int Z, int Degrees);

/// <summary>Verbatim Downhill Jam type-5 barrel constructor inputs.</summary>
internal readonly record struct NdsDownhillJamBarrelPlacement(int X, int Y, int Z, int Degrees)
{
    internal static bool TryRead(ReadOnlySpan<byte> data, int poolStart,
        IReadOnlyList<(uint Tag, int Value, int At)> record, out NdsDownhillJamBarrelPlacement barrel)
    {
        barrel = default;
        int? type = null, position = null, yaw = null;
        int models = 0;
        foreach (var (tag, value, at) in record)
        {
            switch (tag)
            {
                case 1:
                    if (type.HasValue) return false;
                    type = value;
                    break;
                case 10:
                    int offset = unchecked(at + value);
                    if (position.HasValue || offset < poolStart || offset > data.Length - 12) return false;
                    position = offset;
                    break;
                case 12:
                    int name = unchecked(at + value);
                    if (name < poolStart || name >= data.Length || !data[name..].StartsWith("constructionbarrel\0"u8))
                        return false;
                    models++;
                    break;
                case 19:
                    if (yaw.HasValue) return false;
                    yaw = value;
                    break;
            }
        }

        if (type != 5 || models != 2 || position is not int origin)
            return false;

        barrel = new(BinaryPrimitives.ReadInt32LittleEndian(data[origin..]),
            BinaryPrimitives.ReadInt32LittleEndian(data[(origin + 4)..]),
            BinaryPrimitives.ReadInt32LittleEndian(data[(origin + 8)..]), yaw ?? 0);
        return true;
    }
}
