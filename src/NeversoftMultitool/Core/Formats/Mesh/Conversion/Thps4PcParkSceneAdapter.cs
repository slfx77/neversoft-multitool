// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Admits the existing manifest-composed THPS4 Windows main, camera-relative sky and optional static shell.</summary>
/// <remarks>The prepared portable colors, textures and alpha modes remain authoritative. This does not reinterpret
/// raw Xbox passes. Callers use the ordinary linear-light program and encoded display blending for Blend materials,
/// with an opaque backing and no raw-source draw schedule. The original NMT document remains independently owned.</remarks>
internal static class Thps4PcParkSceneAdapter
{
    internal const string SourceFormat = "THPS4 Windows park";

    /// <summary>Copies a complete supported authored composition without acquiring inputs or changing its source document.</summary>
    /// <param name="document">The stable output of the existing THPS4 manifest-backed composer.</param>
    /// <param name="sourceIdentity">The exact retained source identity.</param>
    /// <param name="scene">The owned native snapshot, or null after refusal.</param>
    /// <param name="reason">The concise unsupported prepared behavior.</param>
    /// <param name="token">Cancels layer validation and copying before publication.</param>
    /// <returns>Whether all visible main, sky and declared shell draws can be represented.</returns>
    /// <exception cref="ArgumentNullException">The source document is null.</exception>
    /// <exception cref="ArgumentException">The source identity is blank.</exception>
    /// <exception cref="InvalidDataException">The prepared graph or geometry has invalid index domains.</exception>
    /// <exception cref="OperationCanceledException">Preparation was canceled.</exception>
    /// <remarks>Time and owned space are linear in graph, geometry and encoded image bytes; no provider work occurs.</remarks>
    internal static bool TryAdapt(ModelDocument document, string sourceIdentity,
        [NotNullWhen(true)] out SharedDocument? scene, out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceIdentity);
        token.ThrowIfCancellationRequested();
        scene = null;
        var compositions = document.NativeMetadata.OfType<Thps4PcLevelCompositionMetadata>().ToArray();
        if (document.SourceKind != ModelSourceKind.XbxScene || document.NativeSource is not XbxSceneNativeSource source
            || compositions.Length != 1 || !KnownComposition(compositions[0]))
        {
            reason = "A complete authored THPS4 Windows main/sky composition is required.";
            return false;
        }
        var composition = compositions[0];
        return PreparedXbxParkSceneAdapter.TryAdapt(document, sourceIdentity, SourceFormat, composition,
            usedMeshes => LayerReason(document, source.Scene, composition, usedMeshes, token),
            out scene, out reason, token);
    }

    /// <summary>Checks the composer's basename-only ownership declaration without guessing companion names.</summary>
    /// <param name="value">The declaration emitted after the authored main/sky/shell join.</param>
    /// <returns>Whether every declared role is present and distinct.</returns>
    private static bool KnownComposition(Thps4PcLevelCompositionMetadata value) =>
        !string.IsNullOrWhiteSpace(value.StructureName) && IsSceneName(value.LevelSceneName)
        && IsSceneName(value.SkySceneName)
        && !string.Equals(value.LevelSceneName, value.SkySceneName, StringComparison.OrdinalIgnoreCase)
        && (value.OuterShellSceneName is null || IsSceneName(value.OuterShellSceneName)
            && !string.Equals(value.OuterShellSceneName, value.LevelSceneName, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(value.OuterShellSceneName, value.SkySceneName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Validates the exact delimiter-free filename convention used by the THPS4 composer.</summary>
    /// <param name="name">A host-independent metadata basename.</param>
    /// <returns>Whether it is a nonempty scene stem followed by the original suffix.</returns>
    private static bool IsSceneName(string name) => !string.IsNullOrWhiteSpace(name)
        && name.Length > Thps4PcDatSceneFile.SceneSuffix.Length
        && name.AsSpan().IndexOfAny('/', '\\', ':') < 0
        && Thps4PcDatSceneFile.IsCandidateFileName(name)
        && name.EndsWith(Thps4PcDatSceneFile.SceneSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Checks reachable draw roles against the retained main-sector identities and declared optional shell.</summary>
    /// <param name="document">The borrowed prepared scene.</param>
    /// <param name="source">The retained original main scene, never a guessed bank.</param>
    /// <param name="composition">The already validated role declaration.</param>
    /// <param name="usedMeshes">Reachability computed by the common graph admission.</param>
    /// <param name="token">Cancels source and draw traversal.</param>
    /// <returns>A refusal if any authored layer is missing, mixed or falsely camera-relative.</returns>
    private static string? LayerReason(ModelDocument document, XbxScene.XbxScene source,
        Thps4PcLevelCompositionMetadata composition, IReadOnlyList<bool> usedMeshes, CancellationToken token)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var checksums = new HashSet<uint>();
        foreach (var sector in source.Sectors)
        {
            token.ThrowIfCancellationRequested();
            if (!checksums.Add(sector.Checksum) || !names.Add(XbxGeometryWriter.SectorMeshName(sector, string.Empty)))
            {
                return "The prepared park has ambiguous main-sector identities.";
            }
        }
        var main = false;
        var sky = false;
        var shell = false;
        var overlays = document.NativeMetadata.OfType<CollisionOverlayRenderMetadata>().ToArray();
        if (overlays.Length > 1 || overlays is [{ TriangleCount: <= 0 }])
        {
            return "The prepared park has ambiguous collision-overlay ownership.";
        }
        long overlayTriangles = 0;
        for (var index = 0; index < usedMeshes.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (!usedMeshes[index])
            {
                continue;
            }
            var mesh = document.Meshes[index];
            foreach (var primitive in mesh.Primitives)
            {
                if (primitive.Indices.Length == 0)
                {
                    continue;
                }
                var isSky = primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any();
                if (mesh.Name.StartsWith("sky__", StringComparison.Ordinal))
                {
                    if (!isSky)
                    {
                        return "The authored sky must retain its camera-relative declaration.";
                    }
                    sky = true;
                }
                else if (mesh.Name.StartsWith("shell__", StringComparison.Ordinal))
                {
                    if (isSky || composition.OuterShellSceneName is null)
                    {
                        return "The authored outer shell must remain declared static geometry.";
                    }
                    shell = true;
                }
                else if (mesh.Name == "collision_overlay" && overlays.Length == 1)
                {
                    if (isSky || primitive.Name != "collision_overlay"
                        || document.Materials[primitive.MaterialIndex].Name != "collision_overlay")
                    {
                        return "The prepared collision overlay does not match its declared geometry.";
                    }
                    overlayTriangles += primitive.TriangleCount;
                }
                else if (!isSky && (mesh.Name.StartsWith(LevelModels.Prefix, StringComparison.Ordinal)
                                    || mesh.Name.StartsWith(LevelPeople.Prefix, StringComparison.Ordinal)))
                {
                    // What the level's nodes put there belongs to no sector of the main scene.
                }
                else
                {
                    if (isSky || !names.Contains(mesh.Name))
                    {
                        return "The prepared main draw has no exact retained source-sector identity.";
                    }
                    main = true;
                }
            }
        }
        if (overlays.Length == 1 && overlayTriangles != overlays[0].TriangleCount)
        {
            return "The prepared collision overlay does not match its declared triangle count.";
        }
        return main && sky && shell == (composition.OuterShellSceneName is not null)
            ? null : "Every declared main, sky and outer-shell layer requires visible geometry.";
    }
}
