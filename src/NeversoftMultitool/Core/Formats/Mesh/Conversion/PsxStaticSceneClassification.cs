// SPDX-License-Identifier: 0BSD
using System.Text.Json;
using System.Text.Json.Nodes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Identifies the source revision and rendering rules attached to an immutable PSX scene.</summary>
internal static class PsxStaticSceneClassification
{
    private static string Surface(ushort revision) => revision == 6 ? "prepared-portable-surface" :
        revision == 4 ? "source-unlit-affine-packet-nearest-opaque-mask" : "source-unlit-packet-nearest-opaque-mask";

    private static string Animation(ushort revision) => revision == 6 ? "emitted-local-channels-in-seconds" : "rigid-static";

    internal static JsonObject Create(ushort revision) => new()
    {
        [$"neversoftPsxV{revision}"] = new JsonObject
        {
            ["version"] = 1,
            ["sourceVersion"] = revision,
            ["surfacePolicy"] = Surface(revision),
            ["animationPolicy"] = Animation(revision)
        }
    };

    internal static bool Matches(SharedModelDocument scene, ushort revision)
    {
        if (scene.SourceFormat != "PSX" || scene.ExtrasJson is null) return false;
        using var extras = JsonDocument.Parse(scene.ExtrasJson);
        return extras.RootElement.TryGetProperty($"neversoftPsxV{revision}", out var marker) && marker.ValueKind == JsonValueKind.Object &&
            marker.TryGetProperty("version", out var version) && version.ValueKind == JsonValueKind.Number &&
            version.TryGetInt32(out var schema) && schema == 1 &&
            marker.TryGetProperty("sourceVersion", out var sourceVersion) && sourceVersion.ValueKind == JsonValueKind.Number &&
            sourceVersion.TryGetInt32(out var stored) && stored == revision &&
            marker.TryGetProperty("surfacePolicy", out var surface) && surface.ValueKind == JsonValueKind.String &&
            surface.GetString() == Surface(revision) &&
            marker.TryGetProperty("animationPolicy", out var animation) && animation.ValueKind == JsonValueKind.String &&
            animation.GetString() == Animation(revision);
    }
}
