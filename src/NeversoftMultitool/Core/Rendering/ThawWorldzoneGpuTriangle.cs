// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.GsDump;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>A triangle's fixed-point coverage and interpolation parameters for the WorldZone shader.</summary>
[StructLayout(LayoutKind.Explicit, Size = 256)]
internal readonly struct ThawWorldzoneGpuTriangle
{
    private const uint PerspectiveFlag = 1u;
    private const uint GouraudFlag = 1u << 1;
    private const uint TexturedFlag = 1u << 2;
    private const uint OrthographicMinifyingFlag = 1u << 3;

    [field: FieldOffset(0)] internal int MinX { get; }
    [field: FieldOffset(4)] internal int MinY { get; }
    [field: FieldOffset(8)] internal int MaxX { get; }
    [field: FieldOffset(12)] internal int MaxY { get; }

    [field: FieldOffset(16)] internal int MinCa { get; }
    [field: FieldOffset(20)] internal int MinAb { get; }
    [field: FieldOffset(24)] internal int MinBc { get; }
    [field: FieldOffset(28)] internal uint FlatRgba { get; }
    [field: FieldOffset(32)] internal long Area { get; }
    [field: FieldOffset(40)] internal double InvArea { get; }
    [field: FieldOffset(48)] internal long RowCa { get; }
    [field: FieldOffset(56)] internal long RowAb { get; }
    [field: FieldOffset(64)] internal int DxCa { get; }
    [field: FieldOffset(68)] internal int DyCa { get; }
    [field: FieldOffset(72)] internal int DxAb { get; }
    [field: FieldOffset(76)] internal int DyAb { get; }

    [field: FieldOffset(80)] internal double ZA { get; }
    [field: FieldOffset(88)] internal double ZDeltaB { get; }
    [field: FieldOffset(96)] internal double ZDeltaC { get; }
    [field: FieldOffset(104)] internal uint Flags { get; }
    [field: FieldOffset(108)] internal int DrawIndex { get; }

    [field: FieldOffset(112)] internal Vector2 UvA { get; }
    [field: FieldOffset(120)] internal Vector2 UvDeltaB { get; }
    [field: FieldOffset(128)] internal Vector2 UvDeltaC { get; }
    [field: FieldOffset(136)] internal Vector2 DxUv { get; }
    [field: FieldOffset(144)] internal Vector2 DyUv { get; }
    [field: FieldOffset(152)] internal float DxQ { get; }
    [field: FieldOffset(156)] internal float DyQ { get; }
    [field: FieldOffset(160)] internal float QA { get; }
    [field: FieldOffset(164)] internal float QDeltaB { get; }
    [field: FieldOffset(168)] internal float QDeltaC { get; }

    [field: FieldOffset(172)] internal float EyeA { get; }
    [field: FieldOffset(176)] internal float EyeDeltaB { get; }
    [field: FieldOffset(180)] internal float EyeDeltaC { get; }
    [field: FieldOffset(184)] internal float FogA { get; }
    [field: FieldOffset(188)] internal float FogDeltaB { get; }
    [field: FieldOffset(192)] internal float FogDeltaC { get; }
    [field: FieldOffset(196)] internal float TextureWidth { get; }
    [field: FieldOffset(200)] internal float TextureHeight { get; }
    [field: FieldOffset(204)] internal int SourceTriangleIndex { get; }

    [field: FieldOffset(208)] internal Vector4 ColorA { get; }
    [field: FieldOffset(224)] internal Vector4 ColorDeltaB { get; }
    [field: FieldOffset(240)] internal Vector4 ColorDeltaC { get; }

    private ThawWorldzoneGpuTriangle(in ThawRasterVertex a, in ThawRasterVertex b, in ThawRasterVertex c,
        (int MinX, int MinY, int MaxX, int MaxY) bounds, long area, uint flatRgba, bool gouraud, GsTexture? texture,
        int drawIndex, int sourceTriangleIndex)
    {
        MinX = bounds.MinX;
        MinY = bounds.MinY;
        MaxX = bounds.MaxX;
        MaxY = bounds.MaxY;
        FlatRgba = flatRgba;
        Area = area;
        InvArea = 1d / area;
        DrawIndex = drawIndex;
        SourceTriangleIndex = sourceTriangleIndex;

        var ab = new EdgeStep(a, b);
        var bc = new EdgeStep(b, c);
        var ca = new EdgeStep(c, a);
        MinCa = ca.Minimum;
        MinAb = ab.Minimum;
        MinBc = bc.Minimum;
        RowCa = Edge(c, a, 16 * MinX + 8, 16 * MinY + 8);
        RowAb = Edge(a, b, 16 * MinX + 8, 16 * MinY + 8);
        DxCa = ca.Dx;
        DyCa = ca.Dy;
        DxAb = ab.Dx;
        DyAb = ab.Dy;

        ZA = a.Z;
        ZDeltaB = b.Z - a.Z;
        ZDeltaC = c.Z - a.Z;
        QA = a.Q;
        QDeltaB = b.Q - a.Q;
        QDeltaC = c.Q - a.Q;
        EyeA = a.SourceEyeDistance;
        EyeDeltaB = b.SourceEyeDistance - a.SourceEyeDistance;
        EyeDeltaC = c.SourceEyeDistance - a.SourceEyeDistance;
        FogA = a.Fog;
        FogDeltaB = b.Fog - a.Fog;
        FogDeltaC = c.Fog - a.Fog;
        ColorA = a.Color;
        ColorDeltaB = b.Color - a.Color;
        ColorDeltaC = c.Color - a.Color;

        var perspective = a.Q > 0;
        UvA = perspective ? a.UV * a.Q : a.UV;
        UvDeltaB = (perspective ? b.UV * b.Q : b.UV) - UvA;
        UvDeltaC = (perspective ? c.UV * c.Q : c.UV) - UvA;
        var pixelArea = (float)InvArea;
        DxQ = (QDeltaB * ca.Dx + QDeltaC * ab.Dx) * pixelArea;
        DyQ = (QDeltaB * ca.Dy + QDeltaC * ab.Dy) * pixelArea;

        var flags = (perspective ? PerspectiveFlag : 0u) | (gouraud ? GouraudFlag : 0u);
        if (texture != null)
        {
            TextureWidth = texture.Width;
            TextureHeight = texture.Height;
            DxUv = (UvDeltaB * ca.Dx + UvDeltaC * ab.Dx) * pixelArea;
            DyUv = (UvDeltaB * ca.Dy + UvDeltaC * ab.Dy) * pixelArea;
            var texels = new Vector2(TextureWidth, TextureHeight);
            flags |= TexturedFlag;
            if (!perspective && Math.Max((texels * DxUv).LengthSquared(), (texels * DyUv).LengthSquared()) > 1)
            {
                flags |= OrthographicMinifyingFlag;
            }
        }

        Flags = flags;
    }

    internal static bool TryCreate(ThawRasterVertex a, ThawRasterVertex b, ThawRasterVertex c, int width, int height,
        bool gouraud, GsTexture? texture, int drawIndex, int sourceTriangleIndex, out ThawWorldzoneGpuTriangle result)
    {
        result = default;
        if (width <= 0 || height <= 0)
        {
            return false;
        }

        // The third kick supplies the flat color even when the scan converter reverses the winding.
        var flatRgba = Pack(c.Color);
        var area = Edge(a, b, c.X, c.Y);
        if (area == 0)
        {
            return false;
        }

        if (area < 0)
        {
            (b, c) = (c, b);
            area = -area;
        }

        var minX = Math.Max(0, (Math.Min(a.X, Math.Min(b.X, c.X)) + 7) >> 4);
        var minY = Math.Max(0, (Math.Min(a.Y, Math.Min(b.Y, c.Y)) + 7) >> 4);
        var maxX = Math.Min(width - 1, (Math.Max(a.X, Math.Max(b.X, c.X)) - 8) >> 4);
        var maxY = Math.Min(height - 1, (Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 8) >> 4);
        if (maxX < minX || maxY < minY)
        {
            return false;
        }

        result = new ThawWorldzoneGpuTriangle(a, b, c, (minX, minY, maxX, maxY), area, flatRgba, gouraud, texture,
            drawIndex, sourceTriangleIndex);
        return true;
    }

    private static uint Pack(Vector4 color)
    {
        return (uint)Math.Clamp(color.X, 0, 255) | ((uint)Math.Clamp(color.Y, 0, 255) << 8)
            | ((uint)Math.Clamp(color.Z, 0, 255) << 16) | ((uint)Math.Clamp(color.W, 0, 255) << 24);
    }

    private static long Edge(in ThawRasterVertex a, in ThawRasterVertex b, int x, int y) =>
        (long)(b.X - a.X) * (y - a.Y) - (long)(b.Y - a.Y) * (x - a.X);

    private readonly struct EdgeStep(ThawRasterVertex a, ThawRasterVertex b)
    {
        internal int Dx { get; } = 16 * (a.Y - b.Y);
        internal int Dy { get; } = 16 * (b.X - a.X);
        internal int Minimum { get; } = b.Y < a.Y || b.Y == a.Y && b.X > a.X ? 0 : 1;
    }
}
