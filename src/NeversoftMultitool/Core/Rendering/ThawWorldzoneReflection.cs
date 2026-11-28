// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Texture coordinates produced by the ordinary static THAW WorldZone VU1 slot 62.</summary>
internal readonly struct ThawWorldzoneReflection
{
    private readonly Ps2WorldzoneReflectionInput _input;
    private readonly Vector3 _offset;
    private readonly Vector3 _right;
    private readonly Vector3 _up;
    private readonly Vector3 _back;

    private ThawWorldzoneReflection(Ps2WorldzoneReflectionInput input, Vector3 eye,
        Vector3 right, Vector3 up, Vector3 back)
    {
        _input = input;
        _right = right;
        _up = up;
        _back = back;
        var center = input.Center;
        // STROW adds the fixed-point leaf center and camera translation, each truncated separately.
        _offset = (Fixed16(center) - center) + Fixed16(-eye);
    }

    internal static ThawWorldzoneReflection? For(Ps2WorldzonePreparedDraw draw, Vector3 eye,
        Vector3 right, Vector3 up, Vector3 back) => draw.Reflection is { } input
        ? new ThawWorldzoneReflection(input, eye, right, up, back)
        : null;

    internal Vector2 Coordinates(Vector3 sourcePosition, int index) =>
        Project(ToCamera(sourcePosition + _offset), ToCamera(_input.Normals.Span[index]), _input.UScale, _input.VScale);

    private Vector3 ToCamera(Vector3 value) =>
        new(Vector3.Dot(value, _right), Vector3.Dot(value, _up), Vector3.Dot(value, _back));

    private static Vector3 Fixed16(Vector3 v) =>
        new(MathF.Truncate(v.X * 16) / 16, MathF.Truncate(v.Y * 16) / 16, MathF.Truncate(v.Z * 16) / 16);

    internal static Vector2 Project(Vector3 cameraPosition, Vector3 cameraNormal, short uScale, short vScale)
    {
        // SLUS-21295 EE 0x1CA018 scales camera X/Y by the leaf values and Z by 1.4.
        // VU1 568–589 subtracts the projected position from the unnormalized transformed normal.
        var scale = new Vector2(uScale, vScale) / 512f;
        var normal = new Vector2(cameraNormal.X, cameraNormal.Y) * scale;
        var position = new Vector2(cameraPosition.X, cameraPosition.Y) * scale;
        var inverseZ = 1f / (1.4f * cameraPosition.Z);
        if (!float.IsFinite(inverseZ))
        {
            // VU DIV and MUL saturate on overflow, including a vertex on the eye plane.
            var saturated = MathF.CopySign(float.MaxValue, inverseZ);
            return new Vector2(SaturatedCoordinate(normal.X, position.X, saturated),
                SaturatedCoordinate(normal.Y, position.Y, saturated));
        }
        return new Vector2(.5f) + normal - position * inverseZ;
    }

    private static float SaturatedCoordinate(float normal, float position, float reciprocal) =>
        (float)Math.Clamp(.5 + normal - (double)position * reciprocal, -float.MaxValue, float.MaxValue);
}
