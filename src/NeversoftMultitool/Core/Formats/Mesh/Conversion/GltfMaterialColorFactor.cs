// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Materials;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Writes the legal glTF base factor and retains source RGB multipliers above one.</summary>
internal static class GltfMaterialColorFactor
{
    internal const string ExtrasKey = "neversoftBaseColorRgb";

    internal static void Apply(MaterialBuilder builder, Vector4 factor)
    {
        if (factor.X >= 0 && factor.Y >= 0 && factor.Z >= 0 && factor.W is >= 0 and <= 1 &&
            float.IsFinite(factor.X) && float.IsFinite(factor.Y) && float.IsFinite(factor.Z) &&
            (factor.X > 1 || factor.Y > 1 || factor.Z > 1))
        {
            GltfModelExporter.SetMaterialExtra(builder, ExtrasKey, new JsonArray(factor.X, factor.Y, factor.Z));
            factor = Vector4.Min(factor, Vector4.One);
        }
        builder.WithBaseColor(factor);
    }
}
