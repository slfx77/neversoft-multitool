// SPDX-License-Identifier: 0BSD

using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>
///     The sky the interactive viewer draws behind a level, drawn the same way here: layers named
///     <c>sky__</c> or marked <c>neversoftSky</c> are moved onto the eye, painted first in layer
///     order without lighting, and nothing they draw hides the world in front of them. The flat
///     <c>neversoftSkyBackdrop</c> colour goes under them.
/// </summary>
internal static class GlbSky
{
    internal const string BackdropKey = "neversoftSkyBackdrop";
    internal const string LayerColorKey = "neversoftSkyColor";
    private const string Prefix = "sky__";

    /// <summary>The node's sky layer, or null when the node is not sky. Mirrors the viewer's test.</summary>
    internal static int? LayerOf(Node node)
    {
        var mesh = node.Mesh;
        var marked = IsMarked(mesh?.Extras) || IsMarked(node.Extras);
        if (!marked && !IsNamed(node.Name) && !IsNamed(mesh?.Name) && !IsNamed(node.VisualParent?.Name))
        {
            return null;
        }

        return ReadInt(mesh?.Extras, "neversoftSkyLayer") ?? ReadInt(node.Extras, "neversoftSkyLayer") ?? 0;
    }

    /// <summary>Reads an sRGB 0xRRGGBB colour stored under <paramref name="key" />.</summary>
    internal static uint? ReadColor(JsonNode? extras, string key)
    {
        return extras is JsonObject values && values[key] is JsonValue value &&
            value.TryGetValue<long>(out var color) && color is >= 0 and <= 0xFFFFFF
            ? (uint)color
            : null;
    }

    /// <summary>
    ///     Removes the sky triangles from <paramref name="triangles" /> and returns them. A file with
    ///     nothing but sky keeps its sky as ordinary geometry, so it can still be looked at.
    /// </summary>
    internal static List<RenderTriangle> Take(RenderScene scene, List<RenderTriangle> triangles)
    {
        var sky = new List<RenderTriangle>();
        if (!scene.HasWorld)
        {
            return sky;
        }

        var kept = 0;
        for (var index = 0; index < triangles.Count; index++)
        {
            var triangle = triangles[index];
            if (scene.Submeshes[triangle.SubmeshIndex].SkyLayer is null)
            {
                triangles[kept++] = triangle;
            }
            else
            {
                sky.Add(triangle);
            }
        }

        triangles.RemoveRange(kept, triangles.Count - kept);
        return sky;
    }

    /// <summary>Whether a render of this scene has a sky or backdrop to paint.</summary>
    internal static bool Paints(RenderScene scene, List<RenderTriangle> sky) =>
        sky.Count != 0 || scene.SkyBackdrop is not null;

    /// <summary>Paints the backdrop and the sky, centred on the eye, through the given camera.</summary>
    internal static void PaintThroughPose(byte[] pixels, int width, int height, RenderScene scene,
        List<RenderTriangle> sky, ViewPose pose, float nearPlane, int samplesPerPixel)
    {
        FillBackdrop(pixels, scene.SkyBackdrop);
        if (sky.Count == 0)
        {
            return;
        }

        var locked = new List<RenderTriangle>(sky.Count);
        foreach (var triangle in sky)
        {
            locked.Add(Moved(triangle, pose.Eye - scene.Submeshes[triangle.SubmeshIndex].SkyOrigin));
        }

        PaintLayers(pixels, width, height, scene,
            PerspectiveProjector.Project(locked, pose, width, height, nearPlane), samplesPerPixel);
    }

    /// <summary>
    ///     Paints the backdrop and the sky behind an orthographic view. Every ray of such a view points
    ///     the same way, so a sky that follows the camera shows one colour: the one straight ahead.
    /// </summary>
    internal static void PaintOrthographic(byte[] pixels, RenderScene scene, List<RenderTriangle> sky,
        Vector3 forward, float nearPlane)
    {
        const int Sample = 2;
        var probe = new byte[Sample * Sample * 4];
        FillBackdrop(probe, scene.SkyBackdrop);
        if (sky.Count != 0)
        {
            var direction = Vector3.Normalize(forward);
            var pose = new ViewPose(Vector3.Zero,
                MathF.Atan2(-direction.X, -direction.Z) * (180f / MathF.PI),
                MathF.Asin(Math.Clamp(direction.Y, -1f, 1f)) * (180f / MathF.PI),
                1f, Sample, Sample);
            var centred = new List<RenderTriangle>(sky.Count);
            foreach (var triangle in sky)
            {
                centred.Add(Moved(triangle, -scene.Submeshes[triangle.SubmeshIndex].SkyOrigin));
            }

            PaintLayers(probe, Sample, Sample, scene,
                PerspectiveProjector.Project(centred, pose, Sample, Sample, nearPlane), 1);
        }

        Span<byte> colour = stackalloc byte[4];
        for (var channel = 0; channel < 4; channel++)
        {
            var sum = 0;
            for (var pixel = 0; pixel < Sample * Sample; pixel++)
            {
                sum += probe[pixel * 4 + channel];
            }

            colour[channel] = (byte)((sum + Sample * Sample / 2) / (Sample * Sample));
        }

        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            colour.CopyTo(pixels.AsSpan(offset, 4));
        }
    }

    /// <summary>Layers paint in rank order; within one layer the nearer surface wins, as in the viewer.</summary>
    private static void PaintLayers(byte[] pixels, int width, int height, RenderScene scene,
        List<RenderTriangle> projected, int samplesPerPixel)
    {
        var depth = new float[width * height];
        foreach (var layer in projected.GroupBy(triangle => scene.Submeshes[triangle.SubmeshIndex].SkyLayer ?? 0)
                     .OrderBy(static group => group.Key))
        {
            Array.Fill(depth, float.MinValue);
            foreach (var triangle in RenderOrder.Of(layer.ToList(), scene.Submeshes))
            {
                SoftwareRasterizer.RasterizeTriangle(pixels, depth, width, height, triangle, scene.Submeshes,
                    samplesPerPixel);
            }
        }
    }

    private static void FillBackdrop(byte[] pixels, uint? backdrop)
    {
        if (backdrop is not { } colour)
        {
            return;
        }

        ReadOnlySpan<byte> rgba = [(byte)(colour >> 16), (byte)(colour >> 8), (byte)colour, 255];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            rgba.CopyTo(pixels.AsSpan(offset, 4));
        }
    }

    private static RenderTriangle Moved(RenderTriangle triangle, Vector3 offset)
    {
        triangle.Sx0 += offset.X;
        triangle.Sy0 += offset.Y;
        triangle.Z0 += offset.Z;
        triangle.Sx1 += offset.X;
        triangle.Sy1 += offset.Y;
        triangle.Z1 += offset.Z;
        triangle.Sx2 += offset.X;
        triangle.Sy2 += offset.Y;
        triangle.Z2 += offset.Z;
        return triangle;
    }

    private static bool IsNamed(string? name) => name?.StartsWith(Prefix, StringComparison.Ordinal) == true;

    private static bool IsMarked(JsonNode? extras) =>
        extras is JsonObject values && values["neversoftSky"] is JsonValue value &&
        value.TryGetValue<bool>(out var marked) && marked;

    private static int? ReadInt(JsonNode? extras, string key) =>
        extras is JsonObject values && values[key] is JsonValue value && value.TryGetValue<int>(out var number)
            ? number
            : null;
}
