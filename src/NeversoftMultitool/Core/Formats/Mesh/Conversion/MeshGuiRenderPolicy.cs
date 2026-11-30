using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class MeshGuiRenderPolicy
{
    /// <summary>Limits checked-row native PNG preparation to original skaters with an implemented full-body camera.</summary>
    internal static bool IsSkaterPngCandidate(ModelDocument document, string fileName, bool namedThps3Skater) =>
        document.NativeSource switch
        {
            PsxNativeSource { File: { Version: 4, IsSuperModel: true } } =>
                PsxSkaterSelectPose.GetBankFileName(fileName) is not null,
            RenderWareDffNativeSource => namedThps3Skater,
            _ => GbaSkaterPortrait.FromSource(document.NativeSource) is not null
        };

    /// <summary>Uses the published native idle for roster rows and keeps checked actors independently renderable.</summary>
    internal static bool CanRenderGif(bool selectedRoster, bool hasIdle, bool hasAnimatedCompatibilityPreview,
        int checkedCount, bool hasCheckedRoster) =>
        (selectedRoster ? hasIdle : hasAnimatedCompatibilityPreview) || checkedCount > 1 || hasCheckedRoster;

    /// <summary>Uses the skater's posed front for an automatic single view and as the origin of named review views.</summary>
    /// <param name="azimuth">The captured single-view azimuth.</param>
    /// <param name="elevation">The captured single-view elevation.</param>
    /// <param name="objectReview">Whether to reuse the existing five object-review views.</param>
    /// <param name="skater">The original skater's evaluated pose, when available.</param>
    /// <param name="gbaPortrait">The cartridge's face landmarks when rendering a GBA skater.</param>
    /// <param name="posedFacing">Optional facing measured on the static DS selection pose.</param>
    /// <returns>The existing preset collection or one unnamed view, preserving current filename policy.</returns>
    internal static IReadOnlyList<RenderView> ResolvePngViews(bool objectReview, float? azimuth, float elevation,
        ScenePoseWorkspace? skater = null, GbaSkaterPortrait? gbaPortrait = null, float? posedFacing = null)
    {
        if (!objectReview && azimuth is { } explicitAngle) return [new RenderView("", explicitAngle, elevation)];
        var facing = posedFacing ?? (skater is null ? null : gbaPortrait?.FacingAzimuth(skater) ?? SkaterFacingAzimuth(skater));
        if (!objectReview) return [new RenderView("", facing ?? -90f, elevation)];
        var views = GlbRenderPresets.ObjectReview;
        if (facing is not { } front)
            return views;
        return views.Select(view => view with { Azimuth = view.Azimuth + front }).ToArray();
    }

    /// <summary>Measures the posed face once, at the first frame played when the Models tab opens.</summary>
    internal static CameraPose? GetOpeningSkaterCamera(SharedDocument scene, CancellationToken token,
        GbaSkaterPortrait? gbaPortrait = null)
        => GetOpeningSkaterCamera(scene, token, gbaPortrait, out _);

    internal static CameraPose? GetOpeningSkaterCamera(SharedDocument scene, CancellationToken token,
        GbaSkaterPortrait? gbaPortrait, out Bounds3? bodyBounds)
    {
        bodyBounds = null;
        token.ThrowIfCancellationRequested();
        var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(scene, cancellationToken: token);
        var pose = evaluator.CreateWorkspace(scene.DefaultSceneIndex, 256L * 1024 * 1024, token, maximumAnimationLayers: 1);
        if (scene.Animations.Count == 0) evaluator.EvaluateRest(pose, token);
        else evaluator.EvaluateClip(pose, 0, 0, token);
        if ((gbaPortrait?.FacingAzimuth(pose) ?? SkaterFacingAzimuth(pose)) is not { } degrees) return null;
        bodyBounds = PsxSkaterBodyFocus.ForView(pose, null, false, token)?.Body;
        // PNG azimuth zero faces +X and -90 faces +Z. Keep the Models view slightly above the subject.
        var azimuth = degrees * MathF.PI / 180f;
        return CameraPose.LookAt(new Vector3(MathF.Cos(azimuth), 0.28f, -MathF.Sin(azimuth)), Vector3.Zero, Vector3.UnitY);
    }

    private static float? SkaterFacingAzimuth(ScenePoseWorkspace pose) =>
        XbxShopSkaterPortrait.FacingAzimuth(pose) ?? PsxSkaterPortrait.FacingAzimuth(pose) ?? DffPs2SkaterPortrait.FacingAzimuth(pose);

    public static bool IsSkeletonPreviewPending(
        bool hasPreviewEntry,
        bool isSameEntry,
        bool isSameSelection)
    {
        return hasPreviewEntry && isSameEntry && isSameSelection;
    }

    public static bool RequiresEntryRebuild(
        bool isPakWorldzone,
        bool hasSupportedLevelObjectCompanion,
        bool supportsExplicitXbxSkeleton,
        bool hasSupportedCollisionOverlayCompanion = false)
    {
        return isPakWorldzone
               || hasSupportedLevelObjectCompanion
               || supportsExplicitXbxSkeleton
               || hasSupportedCollisionOverlayCompanion;
    }

    /// <summary>Identifies rebuilt presentations not reproduced by native PNG preparation.</summary>
    /// <param name="isPlacedDdm">Whether the selected DDM has its required authored PSX placement companion.</param>
    /// <param name="isPakWorldzone">Whether preparation requires a worldzone rebuild.</param>
    /// <param name="hasSupportedLevelObjectCompanion">Whether separate level-object preparation is required.</param>
    /// <param name="supportsExplicitXbxSkeleton">Whether explicit skeleton selection can change preparation.</param>
    /// <param name="hasSupportedCollisionOverlayCompanion">Whether an optional collision overlay is available.</param>
    /// <returns>True when the native command cannot reproduce the required presentation.</returns>
    /// <remarks>Placed DDM parses its authored placements and object bank normally. Native capture requests no
    /// collision overlay, so availability of that additional diagnostic surface does not require a rebuild.</remarks>
    internal static bool RequiresNativeCaptureRebuild(bool isPlacedDdm, bool isPakWorldzone,
        bool hasSupportedLevelObjectCompanion, bool supportsExplicitXbxSkeleton,
        bool hasSupportedCollisionOverlayCompanion) => RequiresEntryRebuild(isPakWorldzone,
        hasSupportedLevelObjectCompanion, supportsExplicitXbxSkeleton,
        !isPlacedDdm && hasSupportedCollisionOverlayCompanion);
}
