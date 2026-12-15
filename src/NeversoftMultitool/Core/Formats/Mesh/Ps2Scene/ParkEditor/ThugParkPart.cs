// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>Why a part stands in a park.</summary>
internal enum ThugParkPartKind
{
    /// <summary>The player placed it.</summary>
    Piece,

    /// <summary>The game puts it around the park.</summary>
    Fence,

    /// <summary>The game builds it under the raised and into the lowered floor.</summary>
    Floor
}

/// <summary>One object of the editor's scene, set into a park.</summary>
/// <param name="SceneObject">The object's checksum.</param>
/// <param name="Position">Where its origin goes, in the park's world units.</param>
/// <param name="Rotation">Quarter turns about the vertical axis. One takes the x axis to the negative z axis.</param>
/// <param name="Kind">Why it is there.</param>
internal readonly record struct ThugParkPart(uint SceneObject, Vector3 Position, int Rotation, ThugParkPartKind Kind)
{
    /// <summary>Takes a place in the object to its place in the park.</summary>
    internal Vector3 ToPark(Vector3 point) => Turn(point, Rotation) + Position;

    /// <summary>Takes a place in the park to its place in the object.</summary>
    internal Vector3 FromPark(Vector3 point) => Turn(point - Position, 4 - Rotation);

    /// <summary>Turns a direction by quarter turns, without rounding.</summary>
    internal static Vector3 Turn(Vector3 vector, int quarters) => (quarters & 3) switch
    {
        1 => new Vector3(vector.Z, vector.Y, -vector.X),
        2 => new Vector3(-vector.X, vector.Y, -vector.Z),
        3 => new Vector3(-vector.Z, vector.Y, vector.X),
        _ => vector
    };
}
