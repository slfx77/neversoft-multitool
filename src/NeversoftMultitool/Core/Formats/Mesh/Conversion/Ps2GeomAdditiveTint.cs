// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Moves a one-colour vertex tint of an additive or subtractive geom mesh into its picture.
/// </summary>
/// <remarks>
///     The GS adds or subtracts texel x vertex colour / 128. Underground 2's park arrows are a blue chevron picture
///     under a yellow tint: blue x yellow is black, so only the picture's cyan edges reach the screen, as green. A
///     portable export restates the source as an alpha-blended layer, and done per factor it keeps the black fill
///     as an opaque film. Multiplying the tint into the picture first lets that restatement see the true product.
///     Any renderer that multiplies picture by vertex colour draws the result exactly as before: the picture
///     carries the tint and the vertex turns white, keeping its alpha.
/// </remarks>
internal static class Ps2GeomAdditiveTint
{
    /// <summary>The tint of a leaf whose blend adds or subtracts and whose vertices all share one colour.</summary>
    /// <returns>Null when the blend is another kind, any vertex has no colour, the colours differ, or it is GS white.</returns>
    internal static (byte R, byte G, byte B)? Find(Ps2GeomLeaf leaf)
    {
        if (Ps2GeomRenderSemantics.ClassifyPortableBakeClass((byte)(leaf.DmaAlpha1 & 0xFF)) == "none" ||
            leaf.Vertices.Length == 0 || !leaf.Vertices[0].HasColor)
        {
            return null;
        }

        var first = leaf.Vertices[0];
        foreach (var vertex in leaf.Vertices)
        {
            if (!vertex.HasColor || vertex.R != first.R || vertex.G != first.G || vertex.B != first.B)
            {
                return null;
            }
        }

        return first is { R: 128, G: 128, B: 128 } ? null : (first.R, first.G, first.B);
    }

    /// <summary>The picture modulated by the tint as the GS does: texel x tint / 128, kept within a byte.</summary>
    internal static byte[] Apply(byte[] png, (byte R, byte G, byte B) tint) =>
        PngExporter.TransformRootRgba8(png, (_, _, memory) =>
        {
            var pixels = memory.Span;
            for (var offset = 0; offset < pixels.Length; offset += 4)
            {
                pixels[offset] = (byte)Math.Min(255, (pixels[offset] * tint.R) >> 7);
                pixels[offset + 1] = (byte)Math.Min(255, (pixels[offset + 1] * tint.G) >> 7);
                pixels[offset + 2] = (byte)Math.Min(255, (pixels[offset + 2] * tint.B) >> 7);
            }
        });

    /// <summary>A name prefix that keeps the tinted copy apart from the plain picture.</summary>
    internal static string NamePrefix(string? prefix, (byte R, byte G, byte B) tint) =>
        $"{prefix}tint{tint.R:X2}{tint.G:X2}{tint.B:X2}_";

    /// <summary>Turns the primitive's vertex colours white, keeping their alpha: the picture now holds the tint.</summary>
    internal static void Whiten(ModelPrimitive primitive)
    {
        var vertices = primitive.Vertices;
        for (var index = 0; index < vertices.Length; index++)
        {
            var color = vertices[index].Color;
            vertices[index] = vertices[index] with { Color = color with { X = 1f, Y = 1f, Z = 1f } };
        }
    }
}
