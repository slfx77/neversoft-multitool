// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>The ordinary THAW VU1 single-sided strip test, in the inspection camera's clip axes.</summary>
internal static class ThawWorldzoneKickCulling
{
    internal static bool IsEligible(Ps2WorldzonePreparedDraw draw) =>
        draw.IsStaticLevel && draw.DrawDispatch == 0x3C &&
        draw.State.DrawSingleSided == true && draw.Billboard is null;

    /// <summary>Eye-at-infinity limit for the fitted inspection view, using source upload order.</summary>
    internal static bool RejectOrthographic(in ThawRasterVertex a, in ThawRasterVertex b,
        in ThawRasterVertex kick, uint? sourceW)
    {
        var flags = sourceW & 0xFFFFu;
        if (flags is not (0 or 0x20))
        {
            return false;
        }

        // Screen Y points down, so this area has the same sign as the limiting VU
        // triple product. Winding must precede the triangle-list parity adjustment.
        double dx1 = (double)b.X - a.X;
        double dy1 = (double)b.Y - a.Y;
        double dx2 = (double)kick.X - a.X;
        double dy2 = (double)kick.Y - a.Y;
        var area = dx1 * dy2 - dy1 * dx2;
        // Each rounded coordinate is within 1/2 of the unrounded 1/16-pixel value.
        // Each edge difference is therefore within 1; bound the two product errors.
        var error = Math.Abs(dx1) + Math.Abs(dy1) + Math.Abs(dx2) + Math.Abs(dy2) + 2;
        return Math.Abs(area) > error && (area < 0) != (flags == 0x20);
    }

    internal static bool Reject(Vector3 a, Vector3 b, Vector3 kick, float near, uint? sourceW, double clipDepthShift = 0)
    {
        // ILW.W reads the low 16 bits of the original kick. Other flag combinations and
        // triangles crossing the near plane keep their usual clipping and drawing path.
        var flags = sourceW & 0xFFFFu;
        if (flags is not (0 or 0x20) || a.Z <= near || b.Z <= near || kick.Z <= near)
        {
            return false;
        }

        // Retail camera setup (SLUS_212.95, 0x1E375C) shifts the determinant origin along
        // view depth by 2*n*f/(n+f). For any f >= n this lies between n and 2*n.
        // The determinant is affine in this shift. Include the unshifted eye to keep
        // uncertain near-silhouette triangles on the existing drawing path.
        // Undoing the viewport divides the tag's clip-Z addition by the viewport scale.
        // Its contribution to the origin is bounded by that shift since (f-n)/(f+n) <= 1.
        var sign = Sign(a, b, kick, Math.Min(0, clipDepthShift));
        return sign != 0 && sign == Sign(a, b, kick, 2d * near + Math.Max(0, clipDepthShift))
            && (sign < 0) != (flags == 0x20);
    }

    private static int Sign(Vector3 a, Vector3 b, Vector3 kick, double offset)
    {
        double az = a.Z - offset;
        double bz = b.Z - offset;
        double cz = kick.Z - offset;

        // VU1 900-936 uses dot(cross(k-1,k-2),k), before strip-parity reordering.
        // The retail Y and Z axis signs cancel in these camera coordinates.
        var x1 = b.Y * az * kick.X;
        var x2 = bz * a.Y * kick.X;
        var y1 = bz * a.X * kick.Y;
        var y2 = b.X * az * kick.Y;
        var z1 = (double)b.X * a.Y * cz;
        var z2 = (double)b.Y * a.X * cz;
        var determinant = x1 - x2 + y1 - y2 + z1 - z2;
        var magnitude = Math.Abs(x1) + Math.Abs(x2) + Math.Abs(y1) + Math.Abs(y2) + Math.Abs(z1) + Math.Abs(z2);
        // Allow for single-precision transformed vertices and VU arithmetic at silhouettes.
        var tolerance = 1e-5 * magnitude;
        if (determinant > tolerance)
        {
            return 1;
        }
        if (determinant < -tolerance)
        {
            return -1;
        }
        return 0;
    }
}
