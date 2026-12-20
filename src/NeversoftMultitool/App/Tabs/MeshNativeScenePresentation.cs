// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SceneAnimationTimeline = Slfx77.Multitool.Core.Models.SceneAnimationTimeline;
using SceneAnimationTimelineClip = Slfx77.Multitool.Core.Models.SceneAnimationTimelineClip;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;
using ScenePoseBounds = Slfx77.Multitool.Core.Models.ScenePoseBounds;
using ScenePoseEvaluator = Slfx77.Multitool.Core.Models.ScenePoseEvaluator;

namespace NeversoftMultitool;

/// <summary>How the Models tab shows a prepared native scene: opening camera, framing, lighting, clock and playback.</summary>
/// <remarks>
///     The Models tab and the viewer-timing window both use these calls, so a measured file opens exactly as the tab
///     opens it. None of them reads a file or touches the view's source.
/// </remarks>
internal static class MeshNativeScenePresentation
{
    /// <summary>Adds the posed full-body opening camera of a skater preview, measured once on the preparation worker.</summary>
    /// <param name="entry">The selected row the result was prepared from.</param>
    /// <param name="result">The prepared result, returned unchanged when it already has a camera or is no skater.</param>
    /// <param name="token">Cancels the pose evaluation.</param>
    /// <returns>The result with its opening camera and body bounds, or the original result.</returns>
    internal static MeshPreviewResult WithOpeningCamera(MeshFileEntry entry, MeshPreviewResult result,
        CancellationToken token)
    {
        if (result is { IsLivePsxLevel: true, SharedScene: { } level, SourceDocument: { } original })
        {
            try
            {
                var layers = level.LayerSets.Count > 0 ? ModelVisibilityMembership.ResolveStates(original, null) : null;
                return result with { PsxLevelFraming = PsxLevelOpeningFraming.Measure(level, layers, token) };
            }
            catch (NotSupportedException)
            {
                // The presenter still has its independently measured scene bounds.
                return result;
            }
        }

        var gbaPortrait = result.GbaPortrait;
        if (result.OpeningSkaterCamera is null && result.SharedScene is { } scene &&
            (result.HasRosterPose || entry.IsThps3Skater || gbaPortrait is not null ||
                DffPs2SkinSceneAdapter.CanCaptureIdleThumbnail(scene)) &&
            MeshGuiRenderPolicy.GetOpeningSkaterCamera(scene, token, gbaPortrait, out var bodyBounds) is { } camera)
        {
            return result with { OpeningSkaterCamera = camera, OpeningSkaterBounds = bodyBounds };
        }

        // A playing PS1 character opens framed on the first frame of its clip, which can lie far from the stored
        // layout of its parts (Doctor Octopus's clips lift him well above it).
        if (result is { OpeningSkaterBounds: null, HasPsxAnimatedCharacter: true, SharedScene: { Animations.Count: > 0 } clip })
        {
            var evaluator = ScenePoseEvaluator.CreateRetainingSourceGeometry(clip, cancellationToken: token);
            var pose = evaluator.CreateWorkspace(clip.DefaultSceneIndex, 256L * 1024 * 1024, token,
                maximumAnimationLayers: 1);
            evaluator.EvaluateClip(pose, 0, 0, token);
            if (ScenePoseBounds.Measure(pose, token) is { } posed)
            {
                return result with { OpeningSkaterBounds = posed };
            }
        }

        return result;
    }

    /// <summary>Gives the unrestricted material clock of a Proving Ground Xbox 360 park with one clip, or null.</summary>
    /// <param name="scene">The admitted shared scene.</param>
    /// <param name="token">Cancels the timeline's validation.</param>
    /// <returns>The timeline the presenter plays, or null when the scene uses ordinary clip playback.</returns>
    internal static SceneAnimationTimeline? CreateTimeline(SharedModelDocument scene, CancellationToken token) =>
        scene.SourceFormat == ProvingGroundXenParkSceneAdapter.SourceFormat && scene.Animations.Count == 1
            ? new SceneAnimationTimeline(scene, [new SceneAnimationTimelineClip(0, null)], token)
            : null;

    /// <summary>Builds the presenter's request for a prepared scene with the Models tab's framing and lighting.</summary>
    /// <param name="scene">The admitted shared scene.</param>
    /// <param name="result">The prepared result, also the presentation's identity.</param>
    /// <param name="timeline">The clock from <see cref="CreateTimeline" />, or null.</param>
    /// <param name="camera">The camera kept from the previous request, or null.</param>
    /// <param name="ps1Settings">Live packet settings for this viewer, or null for the established render policy.</param>
    /// <returns>The presentation the presenter adopts.</returns>
    internal static NativeScenePresentation Create(SharedModelDocument scene, MeshPreviewResult result,
        SceneAnimationTimeline? timeline, NativeSceneCameraState? camera, ScenePs1GpuViewerSettings? ps1Settings = null) =>
        new(scene, result, (bounds, aspect) => Frame(bounds, aspect, result))
        {
            DrawRouteFactory = result.InspectionDrawRoute(ps1Settings),
            Background = result.IsLivePsxLevel && result.Backdrop is { } clear ? clear : new Vector3(0.04f),
            InitialCameraMode = result.IsLivePsxLevel ? CameraMotionMode.Fly : CameraMotionMode.Orbit,
            CollisionOverlay = result.IsLivePsxLevel ? result.CollisionOverlay : null,
            ApplicationTextures = result.ApplicationTextures,
            ColorDomain = result.ColorDomain,
            DisplayBlends = result.DisplayBlends,
            AnimationTimeline = timeline,
            InitialAnimationLoop = scene.SourceFormat != "Zodiac" && !result.PlaysClipOnce,
            LayerVisibility = scene.LayerSets.Count > 0 &&
                              result.SourceDocument is { SourceKind: ModelSourceKind.Psx } psx
                ? ModelVisibilityMembership.ResolveStates(psx, null) : null,
            InitialLightDirection = result.OpeningSkaterCamera is { } opening
                ? MeshPreviewLighting.FromCamera(camera?.Camera.Pose ?? opening)
                : result.HasRosterPose || DffPs2SkinSceneAdapter.UsesNativeRoute(scene)
                    ? MeshPreviewLighting.SkaterKey : null,
            MapCoordinates = result.SourceDocument is { } original
                ? NativeSceneMapAdapter.Create(original.SourceKind, scene, scene.DefaultSceneIndex)
                : null
        };

    /// <summary>Gives the walk eye height the presenter receives: only Game Boy Advance and DS levels have one.</summary>
    /// <param name="result">The prepared result.</param>
    /// <param name="walkEyeHeight">The row's resolved walk eye height, if any.</param>
    /// <returns>The eye height, or null for the presenter's own radius-scaled policy.</returns>
    internal static float? WalkEyeHeight(MeshPreviewResult result, double? walkEyeHeight) =>
        result.SourceDocument?.SourceKind is ModelSourceKind.GbaLevel or ModelSourceKind.NdsLevel
            ? (float?)walkEyeHeight
            : null;

    /// <summary>Shows a skate-shop skater at the first frame of its idle, as the shop does.</summary>
    /// <param name="view">The view that adopted the scene.</param>
    /// <param name="result">The prepared result.</param>
    /// <param name="token">Cancels the sample.</param>
    /// <exception cref="InvalidOperationException">The idle's first frame could not be presented.</exception>
    internal static void SeekShopIdle(NativeSceneView view, MeshPreviewResult result, CancellationToken token)
    {
        if (result.HasShopIdle && !view.Seek(0, 0f, token))
        {
            throw new InvalidOperationException("The skate shop idle could not be presented.");
        }
    }

    /// <summary>Starts the adopted scene's clock: its material timeline, or its first authored clip.</summary>
    /// <param name="view">The just-adopted, active native view.</param>
    /// <param name="presentation">The adopted scene and its initial clip policy.</param>
    /// <exception cref="InvalidOperationException">The view rejects the playback.</exception>
    internal static void StartAnimation(NativeSceneView view, NativeScenePresentation presentation)
    {
        if (presentation.AnimationTimeline is { } timeline)
        {
            if (!view.PlayTimeline(timeline))
            {
                throw view.Snapshot.Failure ?? new InvalidOperationException("Native material playback was rejected.");
            }

            return;
        }

        var animations = presentation.Document.Animations;
        if (animations.Count > 0 && animations[0].DurationSeconds is > 0f and { } duration &&
            !view.Play(0, duration, loop: presentation.InitialAnimationLoop))
        {
            throw view.Snapshot.Failure ?? new InvalidOperationException("Native animation playback was rejected.");
        }
    }

    /// <summary>
    ///     Starts the scene's clip now or, while the view is still presenting its first frame (a software adapter, as in
    ///     the Windows Sandbox, can still be busy when adoption returns), on the view's next state changes. A refusal
    ///     without a failure leaves the scene drawn at its first frame instead of failing the preview.
    /// </summary>
    /// <param name="view">The view that adopted the scene.</param>
    /// <param name="presentation">The adopted scene and its initial clip policy.</param>
    /// <exception cref="Exception">The view's own failure, when it has one.</exception>
    internal static void StartAnimationWhenReady(NativeSceneView view, NativeScenePresentation presentation)
    {
        if (TryStartAnimation(view, presentation))
        {
            return;
        }

        var request = view.Snapshot.RequestIdentity;

        void Retry(object? sender, EventArgs e)
        {
            if (view.Snapshot.RequestIdentity != request || view.Snapshot.Failure is not null ||
                TryStartAnimation(view, presentation))
            {
                view.StateChanged -= Retry;
            }
        }

        view.StateChanged += Retry;
    }

    /// <summary>Starts the clip or timeline once; false when the view refused it without a failure of its own.</summary>
    private static bool TryStartAnimation(NativeSceneView view, NativeScenePresentation presentation)
    {
        var animations = presentation.Document.Animations;
        bool started;
        if (presentation.AnimationTimeline is { } timeline)
        {
            started = view.PlayTimeline(timeline);
        }
        else if (animations.Count > 0 && animations[0].DurationSeconds is > 0f and { } duration)
        {
            started = view.Play(0, duration, loop: presentation.InitialAnimationLoop);
        }
        else
        {
            return true;
        }

        if (!started && view.Snapshot.Failure is { } failure)
        {
            throw failure;
        }

        return started;
    }

    /// <summary>Uses shared finite framing with explicit NMT model-view orientation and navigation bounds.</summary>
    /// <param name="bounds">The scene's measured bounds.</param>
    /// <param name="aspect">The viewport's width divided by its height.</param>
    /// <param name="result">The prepared result, which may name a skater, park or level focus.</param>
    /// <returns>The opening camera with its pivot, lens and navigation limits.</returns>
    internal static CameraNavigationState Frame(Bounds3 bounds, float aspect, MeshPreviewResult result)
    {
        var source = result.SourceDocument?.NativeSource;
        var level = result.PsxLevelFraming;
        var focus = level?.Bounds ?? result.OpeningSkaterBounds ?? result.ParkFocus ??
            (source as NdsLevelNativeSource)?.ParkBounds ?? bounds;
        var eye = result.OpeningSkaterCamera is { } opening ? -opening.Forward :
            result.IsLivePsxLevel || source is GbaLevelNativeSource or GbaDhjCourseNativeSource or NdsLevelNativeSource ||
            result.SharedScene?.SourceFormat is Thug2XbxParkSceneAdapter.SourceFormat or Thps4PcParkSceneAdapter.SourceFormat or
                ThawXenParkSceneAdapter.SourceFormat or P8Ps3ParkSceneAdapter.SourceFormat or
                P8XenParkSceneAdapter.SourceFormat or ProvingGroundXenParkSceneAdapter.SourceFormat ? Vector3.One :
            result.FacesPositiveZ ? new Vector3(-0.45f, 0.28f, 0.85f) : new Vector3(0.45f, 0.28f, -0.85f);
        const float fov = MathF.PI / 3;
        var pose = level?.Fit(aspect, fov) ??
            CameraFraming.Perspective(focus, eye, Vector3.UnitY, fov, aspect, minimumRadius: 0.01).Pose;
        var radius = Math.Max(focus.Radius, 0.01);
        var distance = Vector3.Distance(pose.Position, focus.Center);
        var maximumDistance = Math.Max(distance * 20d, Math.Max(bounds.Radius, radius) * 40d);
        var lens = CameraLens.Perspective(fov, (float)(radius * 0.001),
            (float)(maximumDistance + radius * 2));
        var openingPark = result.OpeningParkCamera;
        var inside = openingPark ?? result.Project8Park?.OpeningCamera(aspect, 10);
        if (inside is not null)
        {
            var pivot = inside.Pose.Position + inside.Pose.Forward * (float)radius;
            // The view toolbar needs finite clipping to switch to orthographic projection.
            var navigationLens = openingPark is null
                ? inside.Lens : CameraLens.Perspective(inside.Lens.VerticalExtent, inside.Lens.Near, lens.Far);
            return new CameraNavigationState(inside.Pose.Position, pivot, Vector3.UnitY, navigationLens,
                new CameraNavigationLimits(radius * 0.01, maximumDistance, (float)(radius * 0.01), (float)(radius * 40)));
        }
        return new CameraNavigationState(pose.Position, focus.Center, Vector3.UnitY, lens,
            new CameraNavigationLimits(radius * 0.01, maximumDistance,
                (float)(radius * 0.01), (float)(radius * 40)));
    }
}
