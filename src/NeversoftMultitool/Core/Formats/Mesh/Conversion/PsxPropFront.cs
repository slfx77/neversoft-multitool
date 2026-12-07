// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Tells which side a still PlayStation prop is pictured from.</summary>
/// <remarks>
///     A version 4 model presents its front along positive Z, and a still picture looks at that side. A prop made
///     only of one-sided faces turned the other way shows nothing from there: fire.psx is three flat flame cards
///     whose every face is turned to negative Z, so the game can only ever show it from behind. Such a prop is
///     pictured from the side its faces show. The rule reads the faces alone; it does not say how the game turns the
///     prop toward its camera.
/// </remarks>
internal static class PsxPropFront
{
    /// <summary>The PNG orbit angle that looks at a model from negative Z; the default, -90, looks from positive Z.</summary>
    internal const float BackAzimuth = 90f;

    /// <summary>The least share of a face normal that must lie along negative Z: within about 2.5 degrees of it.</summary>
    private const float FlatShare = 0.999f;

    /// <summary>
    ///     Whether the model has faces, none of them two-sided, and every one of them is turned away from a viewer
    ///     standing anywhere on its positive Z side.
    /// </summary>
    /// <param name="document">The parser's output for one model, in the pose its parts are stored in.</param>
    /// <returns>True when a picture from the front would be empty and one from behind would not.</returns>
    /// <remarks>
    ///     A triangle's front is the side its corners run counter-clockwise on, as the scene draws it. A triangle with
    ///     no area has no side and is passed over; a model with no other triangle gives false.
    /// </remarks>
    internal static bool ShowsOnlyItsBack(ModelDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var found = false;
        foreach (var mesh in document.Meshes)
        {
            foreach (var part in mesh.Primitives)
            {
                if (part.Topology != ModelPrimitiveTopology.Triangles ||
                    (uint)part.MaterialIndex >= (uint)document.Materials.Count ||
                    document.Materials[part.MaterialIndex].DoubleSided)
                {
                    return false;
                }

                for (var corner = 0; corner + 2 < part.Indices.Length; corner += 3)
                {
                    var a = part.Vertices[part.Indices[corner]].Position;
                    var b = part.Vertices[part.Indices[corner + 1]].Position;
                    var c = part.Vertices[part.Indices[corner + 2]].Position;
                    var normal = Vector3.Cross(b - a, c - a);
                    var length = normal.Length();
                    if (!(length > 0))
                    {
                        continue;
                    }

                    // Turned away from every point with positive Z: the normal has no sideways or upward part to
                    // show the face from an angle, within the rounding of the stored positions.
                    if (!(normal.Z < 0) || -normal.Z < length * FlatShare)
                    {
                        return false;
                    }

                    found = true;
                }
            }
        }

        return found;
    }
}
