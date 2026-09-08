using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Audited bk case-zero rotation and af cell placement, without a camera transform.</summary>
public static class DhjTrackTransforms
{
    public const int CellSpacing = 4096;

    private static readonly int[] QuarterWave = Enumerable.Range(0, 1025)
        .Select(index => (int)Math.Floor(Math.Sin(index * Math.PI / 2048) * 4096 + 0.5)).ToArray();

    public static int Sine(int sourceAngle)
    {
        var n = sourceAngle & 4095;
        if (n >= 3072)
        {
            return -QuarterWave[4096 - n];
        }

        if (n >= 2048)
        {
            return -QuarterWave[n - 2048];
        }

        return n >= 1024 ? QuarterWave[2048 - n] : QuarterWave[n];
    }

    /// <summary>Row-vector world matrix, in source units, with an explicit cell origin.</summary>
    public static Matrix4x4 Build(DhjTrackFile.Pair cell, DhjTrackFile.Placement placement,
        DhjTrackFile.Pair origin = default)
    {
        var r = placement.RotationRaw;
        var sx = Sine(r.X);
        var sy = Sine(r.Y);
        var sz = Sine(r.Z);
        var cx = -Sine(r.X - 1024);
        var cy = -Sine(r.Y - 1024);
        var cz = -Sine(r.Z - 1024);
        // Preserve each Java >>12 boundary. Multiplying ideal rotation
        // matrices and rounding once gives different authored bases.
        var a = (cx * cz) >> 12;
        var b = (cz * sx) >> 12;
        var c = (sy * sz) >> 12;
        var g = (cy * cz) >> 12;
        var j = -((cy * sz) >> 12);
        var m = sy;
        var h = ((b * sy) >> 12) + ((cx * sz) >> 12);
        var k = a - ((c * sx) >> 12);
        var n = -((cy * sx) >> 12);
        var i = -((a * sy) >> 12) + ((sx * sz) >> 12);
        var l = b + ((c * cx) >> 12);
        var o = (cx * cy) >> 12;
        var p = placement.Translation;
        var x = checked(p.X + checked((cell.X - origin.X) * CellSpacing));
        var z = checked(p.Z + checked((cell.Y - origin.Y) * CellSpacing));
        return new Matrix4x4(g / 4096f, h / 4096f, i / 4096f, 0,
            j / 4096f, k / 4096f, l / 4096f, 0,
            m / 4096f, n / 4096f, o / 4096f, 0, x, p.Y, z, 1);
    }
}
