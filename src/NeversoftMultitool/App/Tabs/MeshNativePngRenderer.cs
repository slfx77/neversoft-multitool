using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.Media.Processes;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

/// <summary>Shared GUI and CLI native PNG operation, with unchanged framing, publication and retirement order.</summary>
internal static class MeshNativePngRenderer
{
    /// <summary>Renders the admitted view set without a GLB intermediate, then retires capture before its exact source.</summary>
    /// <param name="source">The transferred immutable document and pre-picker source root.</param>
    /// <param name="outputDir">The selected destination.</param>
    /// <param name="stem">The captured output stem.</param>
    /// <param name="size">The validated long edge.</param>
    /// <param name="azimuth">An absolute orbit angle, or null to face the model's posed front when available.</param>
    /// <param name="elevation">The captured single-view elevation.</param>
    /// <param name="objectReview">Whether to use the original five-view order and suffixes.</param>
    /// <param name="onPublished">Records a path immediately after complete PNG publication.</param>
    /// <param name="nativeCamera">An explicit perspective camera in the prepared scene's coordinates.</param>
    /// <param name="cancellationToken">Cancels pose preparation, capture or the next view; an admitted PNG write finishes.</param>
    /// <returns>Completion after output receipts and native/source cleanup, retaining unresolved input on failure.</returns>
    internal static async Task RenderOwnedAsync(MeshNativePngCaptureSource source, string outputDir,
        string stem, int size, float? azimuth, float elevation, bool objectReview, Action<string> onPublished,
        MeshNativePngCapturePlanResult? nativeCamera, CancellationToken cancellationToken)
    {
        var inputs = new MediaInputOwner(source);
        Exception? failure = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var capture = new NativeSceneCapture();
            inputs = new MediaInputOwner(capture, inputs);
            var plans = PlanNativePngViews(source, size, azimuth, elevation, objectReview, nativeCamera,
                cancellationToken);
            foreach (var (view, plan) in plans)
            {
                cancellationToken.ThrowIfCancellationRequested();
                DecodedImage image;
                if (plan is null)
                {
                    // The original CPU renderer emits a square transparent image for unframeable geometry.
                    image = new DecodedImage(size, size, new byte[checked(size * size * 4)]);
                }
                else
                {
                    var state = source.State;
                    var layers = state.AnimationLayers ??
                        (state.ClipIndex is { } clip ? [new SceneAnimationLayer(clip, state.ClipTimeSeconds)] : []);
                    Task<DecodedImage> Capture(System.Numerics.Vector3? matteBackground) => capture.CaptureAsync(
                        source.AcquireAsync,
                        CreateCaptureRequest(source, plan, layers, state.PresentationTimeSeconds, matteBackground),
                        cancellationToken);
                    image = source.MatteStillPictures
                        ? await MeshBrowserThumbnailCapture.CaptureMatteAsync(background => Capture(background))
                            .ConfigureAwait(false)
                        : await Capture(null).ConfigureAwait(false);
                }
                var suffix = view.Name.Length > 0 ? "_" + view.Name : "";
                var path = Path.Combine(outputDir, stem + suffix + ".png");
                await PngExporter.SavePngAsync(image, path, cancellationToken: CancellationToken.None)
                    .ConfigureAwait(false);
                onPublished(path);
            }
        }
        catch (Exception error)
        {
            failure = error;
        }
        failure = await RetireInputsAsync(inputs, failure).ConfigureAwait(false);
        if (failure is not null)
        {
            // The operation observes this failure only after its retryable ownership markers are complete.
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    internal static NativeSceneCaptureRequest CreateCaptureRequest(MeshNativePngCaptureSource source,
        MeshNativePngCapturePlanResult plan, IReadOnlyList<SceneAnimationLayer> layers, double presentationTime,
        System.Numerics.Vector3? matteBackground = null)
    {
        const long mebibyte = 1024L * 1024;
        var state = source.State;
        var opaque = source.ColorDomain == NativeSceneColorDomain.DisplaySrgbOpaque || source.DisplayBlends is not null ||
            source.OpaqueBackground;
        var appearance = new NativeSceneAppearance(plan.Camera.Pose, plan.Camera.Lens,
            opaque ? matteBackground ?? state.Background : System.Numerics.Vector3.Zero,
            source.LightFromCamera ? MeshPreviewLighting.FromCamera(plan.Camera.Pose) : state.LightDirection,
            source.LightFromCamera ? MeshPreviewLighting.KeyIntensity : state.LightIntensity,
            source.LightFromCamera ? MeshPreviewLighting.Fill : state.Ambient);
        return new NativeSceneCaptureRequest(plan.Width, plan.Height, appearance)
        {
            BackgroundAlpha = opaque ? 1 : 0,
            IgnoreOutputAlpha = opaque,
            ShowCollisionOverlay = source.CollisionOverlay is not null,
            ColorDomain = source.ColorDomain,
            DepthFormat = source.DepthFormat,
            DrawScheduleDigest = source.DrawSchedule?.Digest,
            ApplicationTextureDigest = source.ApplicationTextures?.Digest,
            DisplayBlendsDigest = source.DisplayBlends?.Digest,
            AnimationLayers = layers,
            TimeSeconds = presentationTime,
            LoopClip = false,
            MaximumTargetBytes = 512 * mebibyte,
            MaximumReadbackBytes = 256 * mebibyte
        };
    }

    /// <summary>Measures indexed rest geometry once per view using existing bounded pose and presentation workspaces.</summary>
    /// <param name="source">The admitted immutable scene and the native preview's explicit coordinate policy.</param>
    /// <param name="size">The selected long edge.</param>
    /// <param name="azimuth">The selected single-view azimuth.</param>
    /// <param name="elevation">The selected single-view elevation.</param>
    /// <param name="objectReview">Whether to retain the original five-view order.</param>
    /// <param name="cancellationToken">Cancels validation, allocation, sampling and indexed measurements.</param>
    /// <returns>Small immutable view plans; no pose buffers or preview GPU resources escape this method.</returns>
    /// <remarks>An admitted draw-route factory retains structurally checked source geometry without invoking the factory.
    /// Ordinary scenes preserve strict pose admission; material and native capture admission remain independent.</remarks>
    private static (RenderView View, MeshNativePngCapturePlanResult? Plan)[] PlanNativePngViews(
        MeshNativePngCaptureSource source, int size, float? azimuth, float elevation, bool objectReview,
        MeshNativePngCapturePlanResult? nativeCamera, CancellationToken cancellationToken)
    {
        if (nativeCamera is not null)
        {
            return [(new RenderView("", 0, 0), nativeCamera)];
        }
        // The PSP display is 480 by 272. Only the automatic inspection view uses the selected indoor restart.
        var height = Math.Max(1, (int)Math.Round(size * (272d / 480d)));
        if (!objectReview && azimuth is null && source.Project8Park?.OpeningCamera((float)size / height, elevation) is { } inside)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return [(new RenderView("", 0, elevation), new MeshNativePngCapturePlanResult(size, height, inside))];
        }
        const long workspaceBudget = 256L * 1024 * 1024;
        var evaluator = CreatePoseEvaluator(source, cancellationToken);
        var pose = evaluator.CreateWorkspace(source.SceneIndex, workspaceBudget, cancellationToken);
        var state = source.State;
        evaluator.EvaluateLayers(pose, state.AnimationLayers ??
            (state.ClipIndex is { } clip ? [new SceneAnimationLayer(clip, state.ClipTimeSeconds)] : []),
            state.PresentationTimeSeconds, cancellationToken);
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, workspaceBudget, cancellationToken);
        presentation.Update(pose, presentation.RequiresCamera
            ? new CameraFrame(source.State.Camera, source.State.Lens, 1) : null, cancellationToken);
        var skater = source.GbaPortrait is not null || source.HasPsxCharacterSelectPose ||
            XbxShopSkaterSceneAdapter.UsesNativeRoute(source.Document) ||
            DffPs2SkinSceneAdapter.UsesNativeRoute(source.Document);
        var views = MeshGuiRenderPolicy.ResolvePngViews(objectReview, azimuth, elevation,
            skater ? pose : null, source.GbaPortrait,
            source.NdsPortrait is { } head ? SkaterPortraitCamera.FacingAzimuth(head.Forward) : source.DefaultAzimuth);
        var bodyFocus = source.HasPsxCharacterSelectPose
            ? PsxSkaterBodyFocus.ForView(pose, azimuth, objectReview, cancellationToken) : null;
        var plans = new (RenderView, MeshNativePngCapturePlanResult?)[views.Count];
        for (var index = 0; index < views.Count; index++)
        {
            var view = views[index];
            plans[index] = (view, MeshNativePngCapturePlan.Create(pose, presentation, size,
                view.Azimuth, view.Elevation, cancellationToken, bodyFocus: bodyFocus, parkFocus: source.ParkFocus,
                clipBeforePark: source.Document.SourceFormat == PspProject8ParkFocus.SourceFormat));
        }
        return plans;
    }

    internal static ScenePoseEvaluator CreatePoseEvaluator(MeshNativePngCaptureSource source, CancellationToken token)
    {
        if (source.DrawRouteFactory is not null)
            return ScenePoseEvaluator.CreateRetainingSourceGeometry(source.Document, source.UsesSourceCoordinates, token);
        if (source.HasPsxCharacterSelectPose || source.HasPsxRestCharacter ||
            source.Document.SourceFormat == N64StaticSceneAdapter.SourceFormat ||
            XbxShopSkaterSceneAdapter.KeepsAuthoredBackFaceNormals(source.Document))
        {
            return ScenePoseEvaluator.CreateRetainingSourceMaterials(source.Document, token);
        }
        return source.UsesSourceCoordinates
            ? ScenePoseEvaluator.CreateInSourceCoordinates(source.Document, true, token)
            : new ScenePoseEvaluator(source.Document, token);
    }

    /// <summary>Retires ordered native/source ownership while preserving original causes and failed-owner retry.</summary>
    /// <param name="inputs">The existing composite, ordered native capture before exact source.</param>
    /// <param name="failure">An original preparation, capture or writer error, or null after successful outputs.</param>
    /// <returns>The original failure, cleanup failure, their ordered aggregate, or null after successful retirement.</returns>
    internal static async Task<Exception?> RetireInputsAsync(MediaInputOwner inputs, Exception? failure)
    {
        try
        {
            await inputs.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception cleanup)
        {
            // Use a private projection key: the workflow's cached projection must see the final marker below.
            var upstream = AssetInputRetirement.GetRetirement(cleanup, "MeshNativePng.CleanupPrerequisites",
                [[StreamingMediaProcess.RetirementDataKey]], []);
            cleanup.Data[StreamingMediaProcess.RetirementDataKey] = upstream is null
                ? inputs : new MediaInputOwner(inputs, upstream);
            return failure is null ? cleanup : new AggregateException(failure, cleanup);
        }
        return failure;
    }

}
