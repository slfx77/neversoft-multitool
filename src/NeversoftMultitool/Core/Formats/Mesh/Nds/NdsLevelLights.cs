// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>The words written to GX LIGHT_VECTOR and LIGHT_COLOR. An unused slot receives only a black color.</summary>
internal readonly record struct NdsGxLight(uint? VectorWord, uint ColorWord);

/// <summary>Version-two level light rig, selected at an object's original world translation.</summary>
internal sealed class NdsLevelLights
{
    private readonly PointLight[] _points;
    private readonly Plane[] _planes;
    private readonly Volume[] _volumes;

    private NdsLevelLights(PointLight[] points, Plane[] planes, Volume[] volumes) =>
        (_points, _planes, _volumes) = (points, planes, volumes);

    internal bool UsesDefaultRig => _points.Length == 0;

    // ARM9 020C0B74 opens ".\\" + the original visual-set name + ".lights" and fixes up
    // these three consecutive tables. Volumes can reference the planes in a different order.
    internal static bool TryRead(ReadOnlySpan<byte> data, [NotNullWhen(true)] out NdsLevelLights? rig)
    {
        rig = null;
        if (data.Length < 16 || !data[..4].SequenceEqual("LOL\x02"u8))
            return false;
        var pointCount = I32(data, 4);
        var planeCount = I32(data, 8);
        var volumeCount = I32(data, 12);
        if (pointCount < 0 || planeCount < 0 || volumeCount < 0 ||
            16 + 24L * pointCount + 16L * planeCount + 12L * volumeCount != data.Length)
            return false;

        var points = new PointLight[pointCount];
        var planes = new Plane[planeCount];
        var volumes = new Volume[volumeCount];
        var at = 16;
        for (var i = 0; i < points.Length; i++, at += 24)
        {
            var radius = I32(data, at + 12);
            if (radius < 0 || ((long)radius * radius + 2048) >> 12 > int.MaxValue)
                return false;
            points[i] = new PointLight(I32(data, at), I32(data, at + 4), I32(data, at + 8), radius,
                U16(data, at + 16), I16(data, at + 18), I16(data, at + 20), I16(data, at + 22));
        }
        for (var i = 0; i < planes.Length; i++, at += 16)
            planes[i] = new Plane(I32(data, at), I32(data, at + 4), I32(data, at + 8), I32(data, at + 12));
        for (var i = 0; i < volumes.Length; i++, at += 12)
        {
            var first = U16(data, at);
            var count = U16(data, at + 2);
            if (first + count > planeCount) return false;
            // The volume branch at 020C0810 uses only the first strength (offset +6).
            volumes[i] = new Volume(first, count, U16(data, at + 4), I16(data, at + 6), I16(data, at + 10));
        }
        rig = new NdsLevelLights(points, planes, volumes);
        return true;
    }

    internal bool TrySelect(int worldX, int worldY, int worldZ, out NdsGxLight[] slots)
    {
        slots = [];
        var selected = new NdsGxLight[4];
        var count = 0;
        if (UsesDefaultRig)
        {
            // The empty point table selects these two lights in Sk8land (020C089C)
            // and Downhill Jam (020B2E18).
            Append(selected, ref count, 4095, 0, 0, 0x7fff);
            Append(selected, ref count, 0, 0, 4095, 0x7fff);
        }
        else
        {
            var p = 0;
            var v = 0;
            while (true)
            {
                Direction delta = default;
                while (p < _points.Length && !_points[p].Contains(worldX, worldY, worldZ, out delta)) p++;
                while (v < _volumes.Length && !Contains(_volumes[v], worldX, worldY, worldZ)) v++;
                if (p == _points.Length && v == _volumes.Length) break;
                // 020C0560 and 020C07F0 walk each original list in order and compare their signed priorities.
                // Neither branch advances for matching equal priorities across the two lists.
                if (p < _points.Length && v < _volumes.Length && _points[p].Priority == _volumes[v].Priority)
                    return false;
                if (p < _points.Length && (v == _volumes.Length || _points[p].Priority < _volumes[v].Priority))
                {
                    if (!ApplyPoint(_points[p++], delta, selected, ref count)) return false;
                }
                else
                {
                    var volume = _volumes[v++];
                    if (!Apply(selected, ref count, 0, 4095, 0, volume.Color, volume.Strength)) return false;
                }
            }
        }
        for (var slot = count; slot < 4; slot++)
            selected[slot] = new NdsGxLight(null, (uint)slot << 30);
        slots = selected;
        return true;
    }

    private bool Contains(Volume volume, int x, int y, int z)
    {
        for (var i = volume.FirstPlane; i < volume.FirstPlane + volume.PlaneCount; i++)
        {
            var plane = _planes[i];
            // 02005D5C rounds its fixed-point dot product to a signed word before 020C09DC shifts it again.
            var sum = (Int128)x * plane.X + (Int128)y * plane.Y + (Int128)z * plane.Z;
            var dot = unchecked((int)((sum + 2048) >> 12));
            if ((dot >> 10) < plane.Distance) return false;
        }
        return true;
    }

    private static bool ApplyPoint(PointLight light, Direction delta, NdsGxLight[] selected, ref int count)
    {
        if (delta.Square == 0) return false;
        // 020C0598 uses DS hardware 64/64 division and 64-bit square root, rounding only after
        // the two integer results have been multiplied. sqrt(4*square) retains the extra half unit.
        var radicand = 4 * delta.Square;
        var root = (long)Math.Sqrt(radicand);
        if (root * root > radicand) root--;
        else if ((root + 1) * (root + 1) <= radicand) root++;
        var scale = ((1L << 56) / delta.Square) * root;
        var numerator = (root >> 1) << 12;
        if (numerator > int.MaxValue) return false; // The game's second division uses a signed 32-bit numerator.
        var fraction = (int)numerator / light.Radius;
        var strength = RoundedProduct(light.NearStrength, 4096 - fraction) + RoundedProduct(light.FarStrength, fraction);
        return Apply(selected, ref count, Normalize(delta.X, scale), Normalize(delta.Y, scale),
            Normalize(delta.Z, scale), light.Color, strength);
    }

    private static int Normalize(int component, long scale)
    {
        var value = (int)(((Int128)component * scale + (1L << 44)) >> 45);
        return value == 4096 ? 4095 : value;
    }

    private static int RoundedProduct(int a, int b) => (int)(((long)a * b + 2048) >> 12);

    private static bool Apply(NdsGxLight[] selected, ref int count, int x, int y, int z, ushort color, int strength)
    {
        if (strength > 0)
        {
            if (count == selected.Length) return false;
            Append(selected, ref count, x, y, z, ScaleColor(color, strength));
        }
        else if (strength < 0)
        {
            // 020BF254 attenuates only the slots already appended, in their original order.
            for (var i = 0; i < count; i++)
                selected[i] = selected[i] with { ColorWord = ((uint)i << 30) |
                    ScaleColor((ushort)selected[i].ColorWord, 4096 + strength) };
        }
        return true;
    }

    private static ushort ScaleColor(ushort color, int strength)
    {
        // 0203F7B4 scales each five-bit channel separately and saturates using an unsigned compare.
        int Channel(int shift) => (int)Math.Min(31u, unchecked((uint)(((color >> shift & 31) * strength) >> 12)));
        return (ushort)(Channel(0) | Channel(5) << 5 | Channel(10) << 10);
    }

    private static void Append(NdsGxLight[] slots, ref int count, int x, int y, int z, ushort color)
    {
        var id = (uint)count << 30;
        var vector = (uint)((x >> 3 & 1023) | (y >> 3 & 1023) << 10 | (z >> 3 & 1023) << 20);
        slots[count++] = new NdsGxLight(id | vector, id | color);
    }

    private static int I32(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt32LittleEndian(data[offset..]);
    private static short I16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16LittleEndian(data[offset..]);
    private static ushort U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);

    private readonly record struct Plane(int X, int Y, int Z, int Distance);
    private readonly record struct Volume(int FirstPlane, int PlaneCount, ushort Color, short Strength, short Priority);
    private readonly record struct Direction(int X, int Y, int Z, long Square);
    private readonly record struct PointLight(int X, int Y, int Z, int Radius, ushort Color,
        short NearStrength, short FarStrength, short Priority)
    {
        internal bool Contains(int x, int y, int z, out Direction delta)
        {
            var dx = unchecked((x >> 10) - X);
            var dy = unchecked((y >> 10) - Y);
            var dz = unchecked((z >> 10) - Z);
            var square = (Int128)dx * dx + (Int128)dy * dy + (Int128)dz * dz;
            if ((square >> 12) >= (((long)Radius * Radius + 2048) >> 12))
            {
                delta = default;
                return false;
            }
            delta = new Direction(dx, dy, dz, (long)square);
            return true;
        }
    }
}
