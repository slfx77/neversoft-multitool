// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.Media.Images;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;

namespace NeversoftMultitool;

internal static class MeshNativeGifRenderer
{
    /// <summary>The one authored idle admitted for this named skater and its original duration.</summary>
    internal static float? GetIdleDuration(Slfx77.Multitool.Core.Models.ModelDocument scene) =>
        scene.Animations is [{ DurationSeconds: { } duration }] && float.IsFinite(duration) && duration > 0 &&
        (XbxShopSkaterSceneAdapter.UsesNativeRoute(scene) || DffPs2SkinSceneAdapter.CanCaptureIdleThumbnail(scene))
            ? duration : null;

    /// <summary>Renders the named skater's authored gameplay idle into one looping, atomically published GIF.</summary>
    internal static async Task<(int Frames, double Duration)> RenderOwnedAsync(MeshNativePngCaptureSource source,
        string outputPath, int size, int fps, float? azimuth, float elevation, Action<string> onPublished,
        CancellationToken token)
    {
        var inputs = new MediaInputOwner(source);
        Exception? failure = null;
        (int Frames, double Duration) result = default;
        try
        {
            token.ThrowIfCancellationRequested();
            ArgumentNullException.ThrowIfNull(onPublished);
            if (source.State.ClipIndex is not (null or 0) || source.State.AnimationLayers is { Count: > 0 } ||
                GetIdleDuration(source.Document) is not { } duration)
                throw new NotSupportedException("The selected skater has no admitted native gameplay idle.");
            var timing = new GifClipTiming(duration, fps);
            var plan = await Task.Run(() => FrameClip(source, timing, size, azimuth, elevation, token), token)
                .ConfigureAwait(false);
            var capture = new NativeSceneCapture();
            inputs = new MediaInputOwner(capture, inputs);
            await StreamingGifWriter.WriteAsync(outputPath, timing, (time, cancellation) =>
            {
                var sampleTime = (float)time;
                var request = MeshNativePngRenderer.CreateCaptureRequest(source, plan,
                    [new SceneAnimationLayer(0, sampleTime)], sampleTime);
                return capture.CaptureAsync(source.AcquireAsync, request, cancellation);
            }, overwrite: true, cancellationToken: token).ConfigureAwait(false);
            onPublished(outputPath);
            result = (timing.FrameCount, timing.Duration);
        }
        catch (Exception error)
        {
            failure = error;
        }
        failure = await MeshNativePngRenderer.RetireInputsAsync(inputs, failure).ConfigureAwait(false);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        return result;
    }

    private static MeshNativePngCapturePlanResult FrameClip(MeshNativePngCaptureSource source, GifClipTiming timing,
        int size, float? azimuth, float elevation, CancellationToken token)
    {
        const long workspaceBudget = 256L * 1024 * 1024;
        var evaluator = MeshNativePngRenderer.CreatePoseEvaluator(source, token);
        var pose = evaluator.CreateWorkspace(source.SceneIndex, workspaceBudget, token, maximumAnimationLayers: 1);
        evaluator.EvaluateClip(pose, 0, 0, token);
        var view = MeshGuiRenderPolicy.ResolvePngViews(false, azimuth, elevation, pose)[0];
        var presentation = ScenePresentationWorkspace.CreateForPose(pose, workspaceBudget, token);
        var reference = presentation.RequiresCamera ? new CameraFrame(source.State.Camera, source.State.Lens, 1) : null;
        presentation.Update(pose, reference, token);
        return MeshNativePngCapturePlan.Create(pose, presentation, size, view.Azimuth, view.Elevation, token,
            timing.FrameCount, index =>
            {
                evaluator.EvaluateClip(pose, 0, (float)timing.SampleTime(index), token);
                presentation.Update(pose, reference, token);
            }) ?? throw new InvalidDataException("The gameplay idle has no visible indexed geometry to frame.");
    }
}
