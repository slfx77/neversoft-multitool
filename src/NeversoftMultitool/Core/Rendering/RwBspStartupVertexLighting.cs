// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Preprojection RGBA in GS byte units for Foundry's rigid, prelit startup atomics.</summary>
internal static class RwBspStartupVertexLighting
{
    // 25B4EC uploads the RenderWare surface coefficients in this scale to VU1.
    private static readonly float SurfaceScale = BitConverter.UInt32BitsToSingle(0x437F0001);

    internal static Vector4[] Prepare(RwBspStartupDraw draw, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(draw);
        token.ThrowIfCancellationRequested();
        if (draw.Lights is not { AmbientEnabled: true, DirectionalMask: 1 << 2 } selection ||
            selection.Setup.Directions is not [_, _, { Active: true } sun])
        {
            throw new InvalidDataException("Foundry startup lighting requires ambient and directional slot 2.");
        }

        var geometry = draw.Geometry;
        if (geometry.Flags != 0x7D || geometry.Vertices.Length == 0 || geometry.Normals is not { } normals ||
            geometry.Colors is not { } colors || geometry.UVs is not { } uvs || normals.Length != geometry.Vertices.Length ||
            colors.Length != normals.Length || uvs.Length != normals.Length)
        {
            throw new InvalidDataException("Foundry startup lighting requires a normal, prelight and UV for each rigid vertex.");
        }

        var localToWorld = draw.LocalToWorld;
        if (!IsRigid(localToWorld) || !float.IsFinite(sun.Pitch) || !float.IsFinite(sun.Heading))
        {
            throw new InvalidDataException("Invalid Foundry startup light rotation or rigid atomic transform.");
        }

        // SetDFFDirectRotation (17DFE8) builds X(pitch) * Y(heading) in row-vector order.
        // Lighting operates on the local signed normal and the negated local light-frame At.
        var (sinPitch, cosPitch) = MathF.SinCos(Radians(sun.Pitch));
        var (sinHeading, cosHeading) = MathF.SinCos(Radians(sun.Heading));
        var at = new Vector3(cosPitch * sinHeading, -sinPitch, cosPitch * cosHeading);
        // 285518 inverts the rigid basis by transposing it; translation is immaterial for a direction.
        var localDirection = Vector3.TransformNormal(-at, Matrix4x4.Transpose(localToWorld));
        var material = draw.Material;
        var ambient = LightRgb(selection.Setup.Ambient, material.Ambient);
        var directional = LightRgb(sun.Color, material.Diffuse);
        var multiplier = RwBspMaterialProgram.ColorScale(new Vector4(material.R, material.G, material.B, material.A));
        var result = new Vector4[normals.Length];
        for (var i = 0; i < result.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var position = geometry.Vertices[i];
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) ||
                !float.IsFinite(uvs[i].X) || !float.IsFinite(uvs[i].Y))
            {
                throw new InvalidDataException("Foundry startup lighting encountered a nonfinite position or UV.");
            }
            var n = normals[i];
            var packed = new Vector3(PackNormal(n.X), PackNormal(n.Y), PackNormal(n.Z));
            var diffuse = MathF.Max(0, Vector3.Dot(packed, localDirection));
            var prelight = colors[i];
            var rgb = new Vector3(prelight.R, prelight.G, prelight.B) + directional * diffuse + ambient;
            result[i] = Vector4.Min(new Vector4(rgb, prelight.A), new Vector4(255)) * multiplier;
        }
        return result;
    }

    // 26E340–26E38C: MUL.S 127, CVT.W.S, SB. The VU consumes the signed byte in units of 1/128.
    private static float PackNormal(float component)
    {
        var packed = MathF.Truncate(component * 127f);
        if (!(packed >= sbyte.MinValue && packed <= sbyte.MaxValue))
        {
            throw new InvalidDataException("Foundry startup normal is outside the signed-byte instancer range.");
        }
        return packed / 128f;
    }

    private static Vector3 LightRgb(Thps3Ps2ParkLighting.Rgb color, float coefficient)
    {
        var scaled = coefficient * SurfaceScale;
        if (!float.IsFinite(scaled) || scaled < 0)
        {
            throw new InvalidDataException("Invalid Foundry startup material lighting coefficient.");
        }
        // 17DE28 uses the same positive EE MUL.S by 0x3B808081 as the material RGB upload.
        var rgb = RwBspMaterialProgram.ColorScale(new Vector4(color.R, color.G, color.B, 0));
        return new Vector3(rgb.X, rgb.Y, rgb.Z) * scaled;
    }

    private static float Radians(float degrees)
    {
        var wrapped = degrees % 360;
        return (wrapped < 0 ? wrapped + 360 : wrapped) * (MathF.PI / 180f);
    }

    private static bool IsRigid(Matrix4x4 m)
    {
        var x = new Vector3(m.M11, m.M12, m.M13);
        var y = new Vector3(m.M21, m.M22, m.M23);
        var z = new Vector3(m.M31, m.M32, m.M33);
        const float tolerance = 1e-5f;
        return m.M14 == 0 && m.M24 == 0 && m.M34 == 0 && m.M44 == 1 &&
               float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) &&
               MathF.Abs(x.LengthSquared() - 1) <= tolerance && MathF.Abs(y.LengthSquared() - 1) <= tolerance &&
               MathF.Abs(z.LengthSquared() - 1) <= tolerance && MathF.Abs(Vector3.Dot(x, y)) <= tolerance &&
               MathF.Abs(Vector3.Dot(x, z)) <= tolerance && MathF.Abs(Vector3.Dot(y, z)) <= tolerance &&
               Vector3.Dot(Vector3.Cross(x, y), z) > 0;
    }
}
