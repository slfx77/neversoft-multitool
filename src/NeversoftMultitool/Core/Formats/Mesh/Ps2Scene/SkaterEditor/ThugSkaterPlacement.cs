// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>How a player moved a picture on a part.</summary>
/// <param name="X">The move to the side, in percent of the picture.</param>
/// <param name="Y">The move along the height, in percent of the picture.</param>
/// <param name="Rotation">The turn in degrees.</param>
/// <param name="Scale">The scale of the texture coordinates in percent, so a larger one draws the picture smaller.</param>
internal sealed record ThugSkaterPlacement(float X, float Y, float Rotation, float Scale)
{
    /// <summary>The change of the part's texture coordinates.</summary>
    internal Matrix3x2 Change
    {
        get
        {
            var half = new Vector2(0.5f);
            return Matrix3x2.CreateTranslation(new Vector2(X, Y) / 100)
                   * Matrix3x2.CreateTranslation(-half)
                   * Matrix3x2.CreateScale(Scale / 100)
                   * Matrix3x2.CreateRotation(float.DegreesToRadians(Rotation))
                   * Matrix3x2.CreateTranslation(half);
        }
    }

    /// <summary>The placement in a choice, or null when the picture stands where the game puts it.</summary>
    /// <exception cref="InvalidDataException">The picture was moved but a number is missing.</exception>
    internal static ThugSkaterPlacement? Of(QbScriptParameters choice)
    {
        return choice.Value("use_default_uv") is 0
            ? new ThugSkaterPlacement(Number("uv_u"), Number("uv_v"), Number("uv_rot"), Number("uv_scale"))
            : null;

        float Number(string name) => choice.Value(name) switch
        {
            float number => number,
            int number => number,
            _ => throw new InvalidDataException($"A moved picture has no '{name}'.")
        };
    }
}
