// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Maps;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Declares an unscaled plan plane for already admitted ordinary native preview geometry.</summary>
/// <remarks>
/// DdmGeometryWriter emits (-x,-y,z); RwGeometryWriter applies its Z-up to Y-up root rotation;
/// PsxGeometryWriter emits (x,-y,-z); GbaModelGeometryWriter emits (x,z,-y) times its existing scale.
/// XbxGeometryWriter retains the Y-up positions of composed THUG2 and THPS4 Windows parks. The native scene adapters retain
/// these preview coordinates, including DFF rest skins and GBA morphs.
/// This adapter declares the resulting numeric X/Z plane, not geographic north, authored terrain, verified
/// physical scale or registration with the independent GBA/GBC pixel maps. It never admits render content,
/// samples poses, transforms geometry, or acquires a source. Shared retains the actual inspection domain,
/// selection and source generation when transferring focus through this frame. The machine unit identifier
/// describes only unchanged numeric preview coordinates; source unit metadata is retained without interpreting
/// its factor as a post-normalization meter scale or rewriting it.
/// </remarks>
internal static class NativeSceneMapAdapter
{
    /// <summary>Identifies one unchanged numeric preview unit without asserting a physical scale.</summary>
    internal const string PreviewUnitId = "nmt.preview-unit";

    /// <summary>Creates the exact source/scene frame, or omits map mode when its preview coordinates are unknown.</summary>
    /// <param name="sourceKind">The original parser family retained by the already admitted preview result.</param>
    /// <param name="document">The same owned scene supplied to the native presenter.</param>
    /// <param name="sceneIndex">The actual presented scene ordinal, independent of duplicate scene labels.</param>
    /// <returns>An explicit Y-up X/Z preview plane, or null for an unsupported family, identity or source basis.</returns>
    /// <exception cref="ArgumentNullException">The scene document is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The presented scene ordinal is absent.</exception>
    /// <remarks>
    /// The caller retains native capability admission and the original source lifetime. No static, material,
    /// skin or animation restriction is added here. Placed worlds use their existing separate presenter;
    /// other parser families require their own demonstrated preview-frame mapping before this adapter accepts
    /// them. An explicit basis must declare canonical Y-up, Z-forward, right-handed coordinates, with
    /// absent or X-right metadata. Reader normalization is provenance, not permission to override those axes.
    /// </remarks>
    internal static MapCoordinateSpace? Create(ModelSourceKind sourceKind, SharedModelDocument document,
        int sceneIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        if ((uint)sceneIndex >= (uint)document.Scenes.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(sceneIndex));
        }
        if (string.IsNullOrWhiteSpace(document.SourceIdentity) || !HasKnownPreviewFrame(sourceKind, document))
        {
            return null;
        }

        return new MapCoordinateSpace(document.SourceIdentity,
            string.Create(CultureInfo.InvariantCulture, $"scene:{sceneIndex}"), PreviewUnitId,
            Vector3.Zero, Vector3.UnitX, Vector3.UnitZ);
    }

    /// <summary>Matches only current normalized parser/adapter pairs without interpreting names or mesh contents.</summary>
    /// <param name="sourceKind">The actual original parser family.</param>
    /// <param name="document">The admitted native descriptor whose axes must agree with the known writer.</param>
    /// <returns>Whether this scene has a demonstrated Y-up preview frame.</returns>
    private static bool HasKnownPreviewFrame(ModelSourceKind sourceKind, SharedModelDocument document)
    {
        if (document.SourceBasis is { } basis &&
            (basis.Up != Vector3.UnitY || basis.Forward != Vector3.UnitZ ||
             (basis.Right is { } right && right != Vector3.UnitX) ||
             basis.Handedness != SceneHandedness.RightHanded))
        {
            return false;
        }

        return (sourceKind, document.SourceFormat) switch
        {
            (ModelSourceKind.Ddm, "DDM") => true,
            (ModelSourceKind.RenderWareDff, "DFF") => true,
            (ModelSourceKind.Psx, "PSX") => true,
            (ModelSourceKind.GbaModel, "GBA") => true,
            (ModelSourceKind.NdsLevel, "NDS") => true,
            (ModelSourceKind.XbxScene, Thug2XbxParkSceneAdapter.SourceFormat or Thps4PcParkSceneAdapter.SourceFormat) => true,
            _ => false
        };
    }
}
