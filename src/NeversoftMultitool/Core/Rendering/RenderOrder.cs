// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Puts projected triangles in the order they are drawn in.</summary>
internal static class RenderOrder
{
    /// <summary>
    ///     Solid surfaces first, then blended ones from back to front. Layers at one depth keep the order of the file.
    /// </summary>
    /// <remarks>
    ///     The Wii materials with four layers have priority 1000. They keep their relative order and are drawn over everything else.
    ///     The original priorities of other transparent GLB draws may be unavailable.
    /// </remarks>
    public static IEnumerable<RenderTriangle> Of(List<RenderTriangle> triangles, List<RenderSubmesh> submeshes)
    {
        if (!submeshes.Exists(static mesh => mesh.IsBlended || mesh.WiiFourLayer is not null))
        {
            return triangles;
        }

        bool IsLast(RenderTriangle triangle) => triangle.WiiFourLayerUvs is not null;
        bool IsBlended(RenderTriangle triangle) => !IsLast(triangle) && submeshes[triangle.SubmeshIndex].IsBlended;

        // A larger depth is nearer.
        return triangles.Where(triangle => !IsLast(triangle) && !IsBlended(triangle))
            .Concat(triangles.Where(IsBlended).OrderBy(static triangle => triangle.Z0 + triangle.Z1 + triangle.Z2))
            .Concat(triangles.Where(IsLast));
    }
}
