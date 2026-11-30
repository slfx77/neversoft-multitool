// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Native inspection of a composed, cartridge-named DS level and its authored sky.</summary>
internal static class NdsLevelSceneAdapter
{
    internal static bool TryAdapt(ModelDocument document, string identity, [NotNullWhen(true)] out SharedModelDocument? scene,
        out string? reason, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(identity);
        token.ThrowIfCancellationRequested();
        scene = null;
        reason = null;
        if (document.SourceKind != ModelSourceKind.NdsLevel || document.NativeSource is not NdsLevelNativeSource source ||
            !document.NativeMetadata.OfType<NdsLevelCompositionMetadata>().Any(meta => meta.SetId == source.SetId) ||
            document.NativeMetadata.Any(meta => meta is not (NdsLevelCompositionMetadata or CollisionOverlayRenderMetadata or NdsCollisionOverlayRenderMetadata)) ||
            document.Meshes.Count == 0 || document.Skeletons.Count != 0 || document.Animations.Count != 0 ||
            document.PerspectiveCameras.Count != 0)
        {
            reason = "A static Nintendo DS level composed from one named cartridge set is required.";
            return false;
        }

        bool hasOverlay = document.NativeMetadata.OfType<NdsCollisionOverlayRenderMetadata>().Any();
        return NdsStaticSceneAdapter.TryAdapt(document, identity, source.Surfaces, false, hasOverlay, out scene, out reason, token);
    }
}
