// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Projects a named PSP park with its prepared GE terrain, sky, placements and texture levels.</summary>
internal static class PspRemixParkSceneAdapter
{
    internal static bool TryAdapt(ModelDocument document, string sourceIdentity, PspRemixParkCatalog.Park park,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var composition = document.NativeMetadata.OfType<PspLevelCompositionMetadata>().ToArray();
        var (game, format) = park.Game switch
        {
            PspLevelCompositionManifest.Game.Thug2Remix => ("thug2_remix", "THUG2 Remix PSP park"),
            PspLevelCompositionManifest.Game.Project8 => ("project_8", PspProject8ParkFocus.SourceFormat),
            _ => (null, null)
        };
        if (document.SourceKind != ModelSourceKind.XbxScene || document.NativeSource is not XbxSceneNativeSource ||
            format is null || composition is not [var layers] || layers.IsNetworkVariant != park.IsNetworkVariant ||
            layers.Game != game ||
            !Same(layers.StructureName, park.StructureName) || !Same(layers.LevelSceneName, park.Main.EntryName) ||
            !Same(layers.SkySceneName, park.Sky?.EntryName) || !Same(layers.OuterShellSceneName, park.OuterShell?.EntryName))
        {
            scene = null;
            reason = "The composed level does not match the selected PSP park and its layers.";
            return false;
        }
        return PreparedXbxParkSceneAdapter.TryAdapt(document, sourceIdentity, format, layers,
            used => CheckLayers(document, used, layers, token), out scene, out reason, token);
    }

    private static bool Same(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static string? CheckLayers(ModelDocument document, IReadOnlyList<bool> used, PspLevelCompositionMetadata layers,
        CancellationToken token)
    {
        var terrain = false;
        var shell = false;
        for (var i = 0; i < used.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!used[i])
            {
                continue;
            }
            var mesh = document.Meshes[i];
            var sky = mesh.Name.StartsWith("sky__", StringComparison.Ordinal);
            foreach (var primitive in mesh.Primitives)
            {
                if (primitive.Indices.Length == 0)
                {
                    continue;
                }
                if (sky != primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any())
                {
                    return "The selected PSP sky has inconsistent camera-relative geometry.";
                }
                if (mesh.Name.StartsWith("level__", StringComparison.Ordinal))
                {
                    terrain = true;
                }
                else if (mesh.Name.StartsWith("shell__", StringComparison.Ordinal))
                {
                    shell = true;
                }
                else if (!sky)
                {
                    return "The selected PSP park contains an unidentified layer.";
                }
            }
        }
        return terrain && shell == (layers.OuterShellSceneName is not null)
            ? null : "The selected PSP terrain or outer shell is incomplete.";
    }
}
