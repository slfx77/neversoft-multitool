// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp.PixelFormats;
using Layer = NeversoftMultitool.Core.Formats.Mesh.Conversion.Thps4PcOutfitOverlay.Layer;
using Surface = NeversoftMultitool.Core.Formats.Mesh.Conversion.Thps4PcOutfitOverlay.Surface;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Samples a face in pass-zero texture space without changing its original UVs or winding.</summary>
internal sealed class Thps4PcOutfitOverlayRaster(Surface basis, XbxPass basePass, IReadOnlyList<Layer> layers,
    CancellationToken token)
{
    internal Dictionary<int, Rgba32> Colors { get; } = [];
    internal uint ChangedLayers { get; private set; }

    internal void Draw(XbxMesh mesh, int a, int b, int c)
    {
        Colors.Clear();
        ChangedLayers = 0;
        foreach (var layer in layers)
        {
            if (layer.Slot > mesh.ExtraTexCoords.Length || mesh.ExtraTexCoords[layer.Slot - 1].Length != mesh.Vertices.Length)
            {
                throw Bad(mesh, $"missing UV channel {layer.Slot}.");
            }
        }
        var first = mesh.Vertices[a].TexCoord;
        var second = mesh.Vertices[b].TexCoord;
        var third = mesh.Vertices[c].TexCoord;
        var ab = second - first;
        var ac = third - first;
        var area = Cross(ab.X, ab.Y, ac.X, ac.Y);
        if (area == 0)
        {
            if (Vector3.Cross(mesh.Vertices[b].Position - mesh.Vertices[a].Position,
                    mesh.Vertices[c].Position - mesh.Vertices[a].Position) != Vector3.Zero)
            {
                throw Bad(mesh, "a visible face has zero area in its base texture UVs.");
            }

            return;
        }

        // Repeated UVs can extend outside the first tile. Evaluate in the authored UV plane and
        // address the resulting base texel only after interpolating the overlay UVs.
        var xs = TexelRange(mesh, first.X, second.X, third.X, basis.Width, basePass.UAddressing);
        var ys = TexelRange(mesh, first.Y, second.Y, third.Y, basis.Height, basePass.VAddressing);
        for (var y = ys.Min; y <= ys.Max; y++)
        {
            token.ThrowIfCancellationRequested();
            var dy = (y + 0.5) / basis.Height - (first.Y - ys.Origin);
            var row = Surface.Address(y, basis.Height, basePass.VAddressing) * basis.Width;
            for (var x = xs.Min; x <= xs.Max; x++)
            {
                if ((x & 255) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                var dx = (x + 0.5) / basis.Width - (first.X - xs.Origin);
                var wb = Cross(dx, dy, ac.X, ac.Y) / area;
                var wc = Cross(ab.X, ab.Y, dx, dy) / area;
                var wa = 1 - wb - wc;
                if (Math.Min(wa, Math.Min(wb, wc)) < -1e-10)
                {
                    continue;
                }

                var index = row + Surface.Address(x, basis.Width, basePass.UAddressing);
                var color = Shade(mesh, a, b, c, new Vector3((float)wa, (float)wb, (float)wc), basis.Pixels[index]);
                if (Colors.TryGetValue(index, out var previous) && previous != color)
                {
                    throw Bad(mesh, "one face maps different overlay colors to the same base texel.");
                }

                Colors[index] = color;
            }
        }
    }

    private static (int Min, int Max, double Origin) TexelRange(XbxMesh mesh, float u0, float u1, float u2,
        int size, uint address)
    {
        double low = Math.Min(u0, Math.Min(u1, u2));
        double high = Math.Max(u0, Math.Max(u1, u2));
        // An outfit face may cross a tile seam; the 14 retail pros span at most one full period per axis.
        // A face spanning many repeats cannot be split into independent UV charts by assigning whole faces.
        if (!double.IsFinite(low) || !double.IsFinite(high) || high - low > 1.000001)
        {
            throw Bad(mesh, "a face spans more than one base texture period.");
        }

        var origin = address == XbxPass.Clamp ? 0 : Math.Floor(low);
        var min = Math.Ceiling((low - origin) * size - 0.5);
        var max = Math.Floor((high - origin) * size - 0.5);
        if (min < int.MinValue || max >= int.MaxValue)
        {
            throw Bad(mesh, "base UVs exceed the addressable texture range.");
        }

        return ((int)min, (int)max, origin);
    }

    private Rgba32 Shade(XbxMesh mesh, int a, int b, int c, Vector3 weights, Rgba32 basisColor)
    {
        var color = basisColor;
        var alpha = weights.X * VertexAlpha(mesh.Vertices[a]) + weights.Y * VertexAlpha(mesh.Vertices[b]) +
                    weights.Z * VertexAlpha(mesh.Vertices[c]);
        foreach (var layer in layers)
        {
            var uvs = mesh.ExtraTexCoords[layer.Slot - 1];
            var uv = weights.X * uvs[a] + weights.Y * uvs[b] + weights.Z * uvs[c];
            var texel = layer.Texture.Sample(uv, layer.Pass);
            var next = layer.Blend.Apply(color, texel, (layer.Pass.Flags & (1u << 12)) != 0 ? 1f : alpha);
            if (next != color)
            {
                ChangedLayers |= 1u << layer.Slot;
            }

            color = next;
        }
        return color;
    }

    private static float VertexAlpha(XbxVertex vertex) => vertex.HasColor ? vertex.Color.W : 1;

    private static double Cross(double ax, double ay, double bx, double by) => ax * by - ay * bx;

    private static InvalidDataException Bad(XbxMesh mesh, string reason) =>
        new($"THPS4 outfit material 0x{mesh.MaterialChecksum:X8}: {reason}");
}
