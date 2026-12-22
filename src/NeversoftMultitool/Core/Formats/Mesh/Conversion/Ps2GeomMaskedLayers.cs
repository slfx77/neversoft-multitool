// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Gives a surface that is drawn through a stored mask, such as grass that grows through dirt, the mask as its own transparency.</summary>
/// <remarks>
///     The console keeps the alpha of what it drew last. A level draws the dirt, then the same shape with the mask, then the same
///     shape with the grass, which shows as far as the kept alpha says (ALPHA 0x54). No exported format knows such an alpha. One
///     mask often covers a whole landscape, so a patch of ground sees only a few of its texels, while the grass repeats on it.
/// </remarks>
internal sealed class Ps2GeomMaskedLayers
{
    private const byte ThroughMask = 0x54;
    private const ulong ClampBoth = 5;
    private const int LargestPicture = 1024;

    private readonly ILookup<Ps2DestinationAlphaLeafGeometryKey, Ps2GeomLeaf>? _shapes;
    private readonly Ps2TexaTextureResolver? _textures;
    private readonly Ps2Tex0ChecksumResolver? _tex0;
    private readonly Dictionary<(uint Checksum, ulong Texa), DecodedImage?> _decoded = [];
    private readonly Dictionary<uint, byte[]> _made = [];

    /// <summary>Gets the surfaces of a scene ready to be looked up by their shape.</summary>
    /// <param name="surfaces">All surfaces of the scene.</param>
    /// <param name="textures">Finds a texture by checksum.</param>
    /// <param name="tex0">Finds the checksum for surfaces that do not name their texture.</param>
    public Ps2GeomMaskedLayers(IReadOnlyList<Ps2GeomLeaf> surfaces, MeshChecksumTextureResolver? textures, Ps2Tex0ChecksumResolver? tex0)
        : this(surfaces, textures is null ? (Ps2TexaTextureResolver?)null : (checksum, _) => textures(checksum), tex0)
    {
    }

    /// <summary>Gets the surfaces of a level ready, whose textures depend on how the console expands their alpha.</summary>
    /// <param name="surfaces">All surfaces that are drawn.</param>
    /// <param name="textures">Finds a texture by checksum and TEXA register.</param>
    /// <param name="tex0">Finds the checksum for surfaces that do not name their texture.</param>
    public Ps2GeomMaskedLayers(IReadOnlyList<Ps2GeomLeaf> surfaces, Ps2TexaTextureResolver? textures, Ps2Tex0ChecksumResolver? tex0)
    {
        (_textures, _tex0) = (textures, tex0);
        if (textures is not null && surfaces.Any(static surface => (byte)surface.DmaAlpha1 == ThroughMask))
        {
            _shapes = surfaces.Where(static surface => surface.Vertices.Length >= 3 && Ps2GeomRenderSemantics.WritesFramebufferAlpha(surface))
                .ToLookup(Ps2GeomDestinationAlphaSynthesis.CreateLeafGeometryKey);
        }
    }

    /// <summary>Finds what to draw in place of a surface that is drawn through a mask.</summary>
    /// <param name="surface">The surface.</param>
    /// <returns>The surface with other corners, its picture and the checksum that goes by, or null for a surface that is drawn as it is.</returns>
    public (Ps2GeomLeaf Surface, uint Checksum, byte[] Picture)? Find(Ps2GeomLeaf surface)
    {
        if (_shapes is null || (byte)surface.DmaAlpha1 != ThroughMask || Picture(surface) is not { } picture)
        {
            return null;
        }

        // The lowest is drawn first, and those that are equally low in the order of the scene.
        Ps2GeomLeaf[] lower =
        [
            .. _shapes[Ps2GeomDestinationAlphaSynthesis.CreateLeafGeometryKey(surface)].OrderBy(static other => other.Pass)
                .TakeWhile(other => other != surface && other.Pass <= surface.Pass).Reverse()
        ];
        var top = surface;
        if (!Array.TrueForAll(lower, other => Ps2SurfaceOrder.IsSame(surface, other)))
        {
            var (aligned, others) = Ps2SurfaceOrder.Align(surface, lower);
            (top, lower) = (aligned, [.. others]);
        }

        if (lower.Length == 0)
        {
            return null;
        }

        var (made, pixels) = Paint(top, picture, [.. lower.Select(other => new Ps2SurfaceTexels(other, Picture(other)))]);
        var png = PngExporter.Encode(pixels);
        // High, like the other pictures this program makes itself.
        var checksum = BitOperations.RotateLeft(Ps2WorldzoneMaterialWriter.ResolvePs2GeomTextureChecksum(surface, _tex0), 7) | 0x80000000u;
        while (_made.TryGetValue(checksum, out var other) && !other.AsSpan().SequenceEqual(png))
        {
            checksum = checksum + 1 | 0x80000000u;
        }

        _made[checksum] = png;
        return (made, checksum, png);
    }

    /// <summary>Gives a surface the alpha that the surfaces below it leave.</summary>
    /// <param name="surface">The surface.</param>
    /// <param name="picture">Its picture.</param>
    /// <param name="below">The surfaces below it, with the same corners, the uppermost first.</param>
    /// <param name="inverse">Whether it shows where that alpha is low.</param>
    /// <returns>The surface with other corners, and its picture.</returns>
    internal static (Ps2GeomLeaf Surface, DecodedImage Picture) Paint(Ps2GeomLeaf surface, DecodedImage picture, Ps2SurfaceTexels[] below,
        bool inverse = false)
    {
        var top = new Ps2SurfaceTexels(surface, picture);
        (int A, int B, int C)[] triangles =
            [.. Enumerable.Range(2, surface.Vertices.Length - 2).Where(i => !surface.Vertices[i].IsStripRestart).Select(static i => (i - 2, i - 1, i))];
        return PictureSize(top, below[0], triangles) is { } size
            ? Painted(top, below, triangles, size, inverse)
            : ByCorner(top, below, picture, inverse);
    }

    /// <summary>The mask hardly changes between two corners, or repeats too often for a picture: each corner takes its own value.</summary>
    private static (Ps2GeomLeaf, DecodedImage) ByCorner(Ps2SurfaceTexels top, Ps2SurfaceTexels[] below, DecodedImage picture, bool inverse)
    {
        Ps2Vertex[] corners = [.. top.Surface.Vertices.Select((corner, i) =>
            corner with { A = (byte)MathF.Round(128f * Shown(below, [.. below.Select(layer => layer.At(i, i, i))], Vector3.UnitX, inverse)) })];
        var pixels = picture.Pixels.ToArray();
        for (var at = 3; at < pixels.Length; at += 4)
        {
            pixels[at] = top.Passes(pixels[at] / 255f) ? (byte)255 : (byte)0;
        }

        return (top.Surface.WithGeometry(corners, top.Surface.SourceBatchStarts), new DecodedImage(picture.Width, picture.Height, pixels));
    }

    /// <summary>Paints the part of the mask that the surface shows, with the surface's own picture repeated over it.</summary>
    private static (Ps2GeomLeaf, DecodedImage) Painted(Ps2SurfaceTexels top, Ps2SurfaceTexels[] below, (int A, int B, int C)[] triangles,
        (Vector2 Low, Vector2 Extent, int Width, int Height) size, bool inverse)
    {
        var (low, extent, width, height) = size;
        Vector2[] places = [.. Enumerable.Range(0, top.Surface.Vertices.Length).Select(i => (below[0].Place(i) - low) / extent)];
        var scale = new Vector2(width, height);
        var pixels = new byte[width * height * 4];
        var nearness = new float[width * height];
        Array.Fill(nearness, float.NegativeInfinity);
        foreach (var (a, b, c) in triangles)
        {
            Vector2 pa = places[a] * scale, pb = places[b] * scale, pc = places[c] * scale;
            var area = Cross(pb - pa, pc - pa);
            if (MathF.Abs(area) < 1e-6f)
            {
                continue;
            }

            var triangle = top.At(a, b, c);
            Ps2SurfaceTexels.Triangle[] lower = [.. below.Select(layer => layer.At(a, b, c))];

            // Two pixels past the edges, so that the neighbours of the last pixels are painted as well.
            Vector2 first = Vector2.Min(pa, Vector2.Min(pb, pc)) - new Vector2(2), last = Vector2.Max(pa, Vector2.Max(pb, pc)) + new Vector2(2);
            for (var y = Math.Max(0, (int)first.Y); y < Math.Min(height, (int)last.Y); y++)
            {
                for (var x = Math.Max(0, (int)first.X); x < Math.Min(width, (int)last.X); x++)
                {
                    var at = new Vector2(x + 0.5f, y + 0.5f);
                    var shares = new Vector3(Cross(pb - at, pc - at), Cross(pc - at, pa - at), Cross(pa - at, pb - at)) / area;
                    var near = Math.Min(shares.X, Math.Min(shares.Y, shares.Z));
                    if (near <= nearness[y * width + x])
                    {
                        continue;
                    }

                    nearness[y * width + x] = near;
                    var color = top.Color(triangle, shares);
                    var alpha = top.Passes(color.W) ? Shown(below, lower, shares, inverse) : 0f;
                    var pixel = pixels.AsSpan((y * width + x) * 4, 4);
                    (pixel[0], pixel[1], pixel[2], pixel[3]) = (Byte(color.X), Byte(color.Y), Byte(color.Z), Byte(alpha));
                }
            }
        }

        Ps2Vertex[] corners = [.. top.Surface.Vertices.Select((corner, i) => corner with { A = 128, U = places[i].X, V = 1f - places[i].Y })];
        return (top.Surface.WithGeometry(corners, top.Surface.SourceBatchStarts, ClampBoth), new DecodedImage(width, height, pixels));
    }

    /// <summary>
    ///     How large the picture must be to show the surface's own as sharp as before, or null when the corners do. Across a wide
    ///     surface it is less sharp, but the picture always shows every texel of the mask.
    /// </summary>
    private static (Vector2 Low, Vector2 Extent, int Width, int Height)? PictureSize(Ps2SurfaceTexels top, Ps2SurfaceTexels mask,
        (int A, int B, int C)[] triangles)
    {
        Vector2 texels = new(mask.Size.Width, mask.Size.Height), ownTexels = new(top.Size.Width, top.Size.Height);
        float widest = 0f, density = 0f;
        Vector2 low = new(float.PositiveInfinity), high = new(float.NegativeInfinity);
        foreach (var (a, b, c) in triangles)
        {
            Vector2 pa = mask.Place(a), pb = mask.Place(b), pc = mask.Place(c), first = Vector2.Min(pa, Vector2.Min(pb, pc)),
                last = Vector2.Max(pa, Vector2.Max(pb, pc)), span = (last - first) * texels;
            (low, high, widest) = (Vector2.Min(low, first), Vector2.Max(high, last), Math.Max(widest, Math.Max(span.X, span.Y)));
            var area = MathF.Abs(Cross(pb - pa, pc - pa));
            if (area > 0f)
            {
                var own = Cross((top.Place(b) - top.Place(a)) * ownTexels, (top.Place(c) - top.Place(a)) * ownTexels);
                density = Math.Max(density, MathF.Sqrt(MathF.Abs(own) / area));
            }
        }

        var extent = high - low;
        var least = extent * texels;
        var size = Vector2.Min(Vector2.Max(extent * density, least), new Vector2(LargestPicture));
        return widest > 1f && extent is { X: > 0f, Y: > 0f } && least is { X: <= LargestPicture, Y: <= LargestPicture }
            ? (low, extent, (int)MathF.Ceiling(size.X), (int)MathF.Ceiling(size.Y))
            : null;
    }

    private static float Shown(Ps2SurfaceTexels[] below, Ps2SurfaceTexels.Triangle[] triangles, Vector3 shares, bool inverse)
    {
        var kept = Kept(below, triangles, shares);
        return inverse ? 1f - kept : kept;
    }

    /// <summary>The alpha the surfaces below leave at a place. A texel that fails its test leaves what was there before.</summary>
    private static float Kept(Ps2SurfaceTexels[] below, Ps2SurfaceTexels.Triangle[] triangles, Vector3 shares)
    {
        for (var i = 0; i < below.Length; i++)
        {
            var alpha = Vector3.Dot(triangles[i].Fade, shares) * below[i].Color(triangles[i], shares).W;
            if (below[i].Passes(alpha))
            {
                return Math.Clamp(alpha, 0f, 1f);
            }
        }

        return 1f;
    }

    private DecodedImage? Picture(Ps2GeomLeaf surface)
    {
        var checksum = Ps2WorldzoneMaterialWriter.ResolvePs2GeomTextureChecksum(surface, _tex0);
        if (_decoded.TryGetValue((checksum, surface.DmaTexa), out var known))
        {
            return known;
        }

        if (checksum == 0 || _textures!(checksum, surface.DmaTexa) is not { } png)
        {
            return _decoded[(checksum, surface.DmaTexa)] = null;
        }

        using var input = new MemoryStream(png, false);
        return _decoded[(checksum, surface.DmaTexa)] = ImageFrameDecoder.DecodeFirstFrame(input, "PNG", validateCompleteImage: true, skipMetadata: false);
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static byte Byte(float value) => (byte)MathF.Round(Math.Clamp(value, 0f, 1f) * 255f);
}
