// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Displays the original Xbox 360 park geometry and vertex colors while its shader inputs are being verified.</summary>
internal static class P8XenParkSceneAdapter
{
    internal const string SourceFormat = "Project 8 Xbox 360 park (vertex colors)";

    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedDocument? scene,
        out string? reason, CancellationToken token) =>
        PreparedXbxParkSceneAdapter.TryAdapt(document, identity, SourceFormat, null, null, out scene, out reason, token);

    internal static string? CheckMaterial(RenderMaterial material) =>
        material.Unlit && material.BaseColor == Vector4.One && material.AlphaMode == ModelAlphaMode.Opaque &&
        material.TextureIndex is null && material.NativeMetadata.Count == 0
            ? null : "The Xbox 360 park preview requires the unlit vertex-color material projection.";
}
