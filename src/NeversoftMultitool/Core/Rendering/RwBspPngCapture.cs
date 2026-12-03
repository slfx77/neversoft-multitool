using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Publishes Foundry WORLD inspection views through the ordered GS software reference.</summary>
internal static class RwBspPngCapture
{
    internal static void Write(RwBspGpuScene scene, string directory, string stem,
        IReadOnlyList<string?> protectedInputs, int size, float? azimuth, float elevation, bool objectReview,
        Action<string> onPublished, CancellationToken token, RwBspRasterCamera? camera = null,
        int timeMilliseconds = 0)
    {
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(protectedInputs);
        ArgumentNullException.ThrowIfNull(onPublished);
        token.ThrowIfCancellationRequested();
        var views = objectReview ? GlbRenderPresets.ObjectReview : [new RenderView("", azimuth ?? -90, elevation)];
        var storage = new ThawWorldzoneGpuFrameStorage();
        foreach (var view in views)
        {
            token.ThrowIfCancellationRequested();
            var selected = camera ?? Fit(scene.Bounds, size, view.Azimuth, view.Elevation);
            if (selected.Width is < 16 or > 4096 || selected.Height is < 16 or > 4096)
            {
                throw new ArgumentException("Camera dimensions must each be between 16 and 4096 pixels.", nameof(camera));
            }
            var frame = new ThawWorldzoneFrame(selected.Width, selected.Height);
            _ = scene.BuildFrame(selected, timeMilliseconds, storage, token, frame);
            // Finish the first render before creating a destination or a publication stage.
            var name = view.Name.Length == 0 ? stem : stem + "_" + view.Name;
            var path = Path.Combine(directory, name + ".png");
            TransactionalOutputFile.WriteTransactionally(path, protectedInputs, temporary =>
                ImageWriter.WritePng(temporary, frame.Width, frame.Height, frame.ReadDisplay()), token);
            onPublished(path);
        }
    }

    private static RwBspRasterCamera Fit(Bounds3 bounds, int size, float azimuth, float elevation)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(size, 16);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(size, 4096);
        if (!float.IsFinite(azimuth) || !float.IsFinite(elevation))
        {
            throw new ArgumentException("WORLD capture requires finite view angles.");
        }
        var yaw = float.DegreesToRadians(azimuth % 360);
        var pitch = float.DegreesToRadians(elevation % 360);
        var outward = new Vector3(MathF.Cos(yaw) * MathF.Cos(pitch), MathF.Sin(pitch),
            -MathF.Sin(yaw) * MathF.Cos(pitch));
        var up = new Vector3(-MathF.Sin(pitch) * MathF.Cos(yaw), MathF.Cos(pitch),
            MathF.Sin(pitch) * MathF.Sin(yaw));
        const float fieldOfView = 45;
        var frame = CameraFraming.Perspective(bounds, outward, up, float.DegreesToRadians(fieldOfView), 1, 1);
        return RwBspRasterCamera.FromLookAt(frame.Pose.Position, bounds.Center, frame.Pose.Up,
            fieldOfView, null, size, size);
    }
}
