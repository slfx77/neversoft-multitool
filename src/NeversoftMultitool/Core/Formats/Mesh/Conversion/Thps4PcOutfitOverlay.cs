// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Bakes the shop material's visible static passes using each pass's authored UV channel.</summary>
internal static class Thps4PcOutfitOverlay
{
    internal sealed record Variant(byte[] Png, int CompositedCount, IReadOnlyDictionary<XbxMesh, ushort[]>? Triangles);

    internal static IReadOnlyList<Variant> Bake(XbxMaterial material, byte[] basePng, MeshChecksumTextureResolver provider,
        IReadOnlyList<XbxMesh> meshes, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (meshes.Count == 0 || material.Passes.Length < 2)
        {
            return [new Variant(basePng, 0, null)];
        }

        var layers = new List<Layer>();
        for (var i = 1; i < material.Passes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var pass = material.Passes[i];
            if (!XbxPassCompositor.CanBakeOverlay(pass))
            {
                continue;
            }

            var png = provider(pass.TextureChecksum);
            if (png == null)
            {
                throw new InvalidDataException($"Missing outfit overlay texture 0x{pass.TextureChecksum:X8}.");
            }

            var image = Surface.Decode(png);
            var fixedMode = pass.BlendMode is 2 or 4 or 6;
            if (fixedMode ? pass.FixedAlpha == 0 : image.IsTransparent(token))
            {
                continue;
            }

            layers.Add(new Layer(i, pass, image, new XbxPassCompositor.OverlayBlend(pass,
                Math.Clamp(pass.FixedAlpha / 128f, 0, 1))));
        }
        if (layers.Count == 0)
        {
            return [new Variant(basePng, 0, null)];
        }

        var basis = Surface.Decode(basePng);
        var raster = new Thps4PcOutfitOverlayRaster(basis, material.Passes[0], layers, token);
        var groups = new List<Group> { new(basis) };
        foreach (var mesh in meshes)
        {
            token.ThrowIfCancellationRequested();
            foreach (var (a, b, c) in XbxGeometryWriter.EnumerateTriangleIndices(mesh))
            {
                token.ThrowIfCancellationRequested();
                raster.Draw(mesh, a, b, c);
                var group = groups.Find(item => item.CanAdd(raster.Colors));
                if (group == null)
                {
                    group = new Group(basis);
                    groups.Add(group);
                }
                group.Add(mesh, (ushort)a, (ushort)b, (ushort)c, raster);
            }
        }
        return groups.Select(group => group.Finish(basePng, groups.Count > 1)).ToArray();
    }

    private sealed class Group(Surface basis)
    {
        private readonly Dictionary<XbxMesh, List<ushort>> _triangles = [];
        private readonly Dictionary<int, Rgba32> _colors = [];
        private uint _changedLayers;

        internal bool CanAdd(Dictionary<int, Rgba32> samples)
        {
            foreach (var (index, color) in samples)
            {
                if (_colors.TryGetValue(index, out var previous) && previous != color)
                {
                    return false;
                }
            }

            return true;
        }

        internal void Add(XbxMesh mesh, ushort a, ushort b, ushort c, Thps4PcOutfitOverlayRaster triangle)
        {
            if (!_triangles.TryGetValue(mesh, out var indices))
            {
                _triangles.Add(mesh, indices = []);
            }

            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
            foreach (var (index, color) in triangle.Colors)
            {
                _colors[index] = color;
            }

            _changedLayers |= triangle.ChangedLayers;
        }

        internal Variant Finish(byte[] basePng, bool split)
        {
            var triangles = split ? _triangles.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray()) : null;
            if (_changedLayers == 0 || !_colors.Any(pair => pair.Value != basis.Pixels[pair.Key]))
            {
                return new Variant(basePng, 0, triangles);
            }

            var pixels = (Rgba32[])basis.Pixels.Clone();
            foreach (var (index, color) in _colors)
            {
                pixels[index] = color;
            }

            using var image = Image.LoadPixelData<Rgba32>(pixels, basis.Width, basis.Height);
            using var stream = new MemoryStream();
            image.SaveAsPng(stream);
            return new Variant(stream.ToArray(), BitOperations.PopCount(_changedLayers), triangles);
        }
    }

    internal sealed record Layer(int Slot, XbxPass Pass, Surface Texture, XbxPassCompositor.OverlayBlend Blend);

    internal sealed record Surface(int Width, int Height, Rgba32[] Pixels)
    {
        internal bool IsTransparent(CancellationToken token)
        {
            for (var i = 0; i < Pixels.Length; i++)
            {
                if ((i & 4095) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                if (Pixels[i].A != 0)
                {
                    return false;
                }
            }
            return true;
        }

        internal static Surface Decode(byte[] png)
        {
            using var image = Image.Load<Rgba32>(png);
            var pixels = new Rgba32[checked(image.Width * image.Height)];
            image.CopyPixelDataTo(pixels);
            return new Surface(image.Width, image.Height, pixels);
        }

        // Filter the four source texels around the requested UV, addressing each neighbor independently.
        internal Vector4 Sample(Vector2 uv, XbxPass pass)
        {
            var x = Axis(uv.X, Width, pass.UAddressing);
            var y = Axis(uv.Y, Height, pass.VAddressing);
            var top = Vector4.Lerp(Texel(x.First, y.First), Texel(x.Second, y.First), x.Fraction);
            var bottom = Vector4.Lerp(Texel(x.First, y.Second), Texel(x.Second, y.Second), x.Fraction);
            return Vector4.Lerp(top, bottom, y.Fraction);
        }

        private Vector4 Texel(int x, int y)
        {
            var p = Pixels[y * Width + x];
            return new Vector4(p.R, p.G, p.B, p.A);
        }

        private static (int First, int Second, float Fraction) Axis(float uv, int size, uint address)
        {
            var normalized = address switch
            {
                0 => uv - Math.Floor(uv),
                1 => Math.Clamp((double)uv, 0, 1),
                _ => throw new InvalidDataException($"Unsupported THPS4 outfit texture address mode {address}.")
            };
            var x = normalized * size - 0.5;
            var first = (int)Math.Floor(x);
            return (Address(first, size, address), Address(first + 1, size, address), (float)(x - first));
        }

        internal static int Address(int value, int size, uint address) => address switch
        {
            0 => ((value % size) + size) % size,
            1 => Math.Clamp(value, 0, size - 1),
            _ => throw new InvalidDataException($"Unsupported THPS4 outfit texture address mode {address}.")
        };
    }
}
