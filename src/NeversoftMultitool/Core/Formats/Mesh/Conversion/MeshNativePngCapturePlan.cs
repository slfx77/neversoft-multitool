using System.Numerics;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Plans the existing tight orthographic PNG crop directly from an already sampled native scene.</summary>
/// <remarks>This portable adapter owns no source, pose, GLB, renderer or GPU resources. Callers serialize
/// measurement with pose/presentation updates and retain their existing source lease through capture.</remarks>
internal static class MeshNativePngCapturePlan
{
    /// <summary>Measures indexed, presented geometry using the CPU renderer's angle and canvas policy.</summary>
    /// <param name="pose">The complete sampled pose whose selected scene will be captured.</param>
    /// <param name="presentation">The current, camera-independent presentation of that exact pose.</param>
    /// <param name="longEdge">The existing GUI output bound, from 16 through 4096 pixels.</param>
    /// <param name="azimuthDegrees">The existing CPU azimuth, without an inferred game-facing direction.</param>
    /// <param name="elevationDegrees">The existing CPU elevation, including either vertical pole.</param>
    /// <param name="cancellationToken">Cancels measurement and final plan admission.</param>
    /// <param name="frameCount">The number of sampled poses sharing this camera. The opening pose is already current.</param>
    /// <param name="sampleFrame">Updates both workspaces in place for each subsequent frame of an animation.</param>
    /// <param name="bodyFocus">Optional single-pose subject for the automatic skater view. All geometry still contributes depth.</param>
    /// <param name="parkFocus">Optional course bounds for fitting the view.</param>
    /// <param name="clipBeforePark">Starts the orthographic view just before the course, inside enclosing world geometry.</param>
    /// <returns>A tight camera/canvas, or null when no referenced geometry exists or both spans are below 0.001.</returns>
    /// <exception cref="ArgumentException">An argument is null or an angle/size is invalid.</exception>
    /// <exception cref="InvalidOperationException">The pose or presentation is unmatched, unpublished, stale or changes during measurement.</exception>
    /// <exception cref="NotSupportedException">Presentation requires a camera-dependent geometry effect.</exception>
    /// <exception cref="ArithmeticException">Geometry or the requested camera cannot be represented by finite camera matrices.</exception>
    /// <exception cref="OperationCanceledException">Measurement was canceled; no partial plan escapes.</exception>
    /// <remarks>Camera-relative sky is excluded from framing; non-sky billboards remain unsupported. A null result requires the caller to emit the original long-edge-square transparent background;
    /// it never means to omit an output. The actual CPU margin is 1.0, not the stale ten-percent comment.
    /// The short edge is truncated with a minimum of one pixel. No bounding-sphere or unused-vertex padding is added.</remarks>
    internal static MeshNativePngCapturePlanResult? Create(ScenePoseWorkspace pose,
        ScenePresentationWorkspace presentation, int longEdge, float azimuthDegrees, float elevationDegrees,
        CancellationToken cancellationToken = default, int frameCount = 1, Action<int>? sampleFrame = null,
        PsxSkaterBodyFocus? bodyFocus = null, Bounds3? parkFocus = null, bool clipBeforePark = false)
    {
        ArgumentNullException.ThrowIfNull(pose);
        ArgumentNullException.ThrowIfNull(presentation);
        ArgumentOutOfRangeException.ThrowIfLessThan(longEdge, 16);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(longEdge, 4096);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frameCount);
        if (frameCount > 1) ArgumentNullException.ThrowIfNull(sampleFrame);
        if (frameCount > 1 && bodyFocus is not null)
            throw new ArgumentException("The skater body bounds apply only to the measured pose.", nameof(bodyFocus));
        if (!float.IsFinite(azimuthDegrees))
        {
            throw new ArgumentOutOfRangeException(nameof(azimuthDegrees));
        }
        if (!float.IsFinite(elevationDegrees))
        {
            throw new ArgumentOutOfRangeException(nameof(elevationDegrees));
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!pose.HasPose || !ReferenceEquals(presentation.Pose, pose) || presentation.PoseVersion != pose.Version)
        {
            throw new InvalidOperationException("Native PNG framing requires the exact current sampled presentation.");
        }
        if (pose.Instances.Any(instance => !presentation.IsSky(instance.NodeIndex) && presentation.IsBillboard(instance.NodeIndex)))
        {
            throw new NotSupportedException("Native PNG framing does not admit camera-dependent world geometry.");
        }
        var alpha = azimuthDegrees * MathF.PI / 180f;
        var theta = elevationDegrees * MathF.PI / 180f;
        var ca = MathF.Cos(alpha);
        var sa = MathF.Sin(alpha);
        var ct = MathF.Cos(theta);
        var st = MathF.Sin(theta);
        var right = new Vector3(-sa, 0, -ca);
        var up = new Vector3(-st * ca, ct, st * sa);
        var outward = new Vector3(ca * ct, st, -sa * ct);
        Bounds3? bounds = null;
        var poseVersion = pose.Version;
        var presentationVersion = presentation.Version;
        for (var frame = 0; frame < frameCount; frame++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (frame > 0)
            {
                sampleFrame!(frame);
                poseVersion = pose.Version;
                presentationVersion = presentation.Version;
            }
            if (!pose.HasPose || presentation.PoseVersion != poseVersion)
                throw new InvalidOperationException("The sampled presentation is stale.");
            var sample = Measure(pose, presentation, right, up, outward, null, cancellationToken, bodyFocus);
            if (pose.Version != poseVersion || presentation.Version != presentationVersion)
                throw new InvalidOperationException("The sampled scene changed during native framing.");
            if (sample is not null)
                bounds = bounds is null ? sample : new Bounds3(Vector3.Min(bounds.Minimum, sample.Minimum),
                    Vector3.Max(bounds.Maximum, sample.Maximum));
        }
        if (bounds is null)
        {
            return null;
        }
        var frameBounds = parkFocus is null ? bounds : ProjectParkFocus(parkFocus, bounds, right, up);
        var span = frameBounds.Maximum - frameBounds.Minimum;
        RequireFinite(span);
        if (span.X < .001f && span.Y < .001f)
        {
            return null;
        }
        var width = longEdge;
        var height = longEdge;
        if (span.X >= span.Y)
        {
            height = ShortEdge(longEdge, span.Y, span.X);
        }
        else
        {
            width = ShortEdge(longEdge, span.X, span.Y);
        }
        // Retain the CPU's supersampled arithmetic; the camera extents cancel the factor of two.
        var pixelsPerUnit = Math.Min(width * 2f / Math.Max(span.X, .001f),
            height * 2f / Math.Max(span.Y, .001f));
        var horizontalHalfExtent = width / (double)pixelsPerUnit;
        var verticalHalfExtent = height / (double)pixelsPerUnit;
        var depthPadding = Math.Max(1d, Math.Max(span.Z, Math.Abs((double)bounds.Maximum.Z) * .0001));
        var eye = Unproject(right, up, outward,
            ((double)frameBounds.Minimum.X + frameBounds.Maximum.X) / 2,
            -((double)frameBounds.Minimum.Y + frameBounds.Maximum.Y) / 2,
            bounds.Maximum.Z + depthPadding);
        var cameraPose = CameraPose.FromBasis(eye, -outward, right, up);
        var provisional = new CameraFrame(cameraPose,
            CameraLens.AuthoredOrthographic(horizontalHalfExtent, verticalHalfExtent, 0, 1), (float)width / height);
        var viewed = InCameraSpace(provisional.View);
        if (viewed.Maximum.Z >= 0)
        {
            throw new ArithmeticException("The native PNG camera cannot place all indexed geometry in front of its eye.");
        }
        var far = Math.Max(1d, -(double)viewed.Minimum.Z) * 1.01;
        var near = 0d;
        if (clipBeforePark && parkFocus != null)
        {
            // Some GE main scenes enclose the entire playable park in a world-space backdrop.
            // Start this orthographic view just before the nearest corner of the collision bounds.
            // Geometry behind the course and the separately projected camera-relative sky stay visible.
            var front = new Vector3(outward.X >= 0 ? parkFocus.Maximum.X : parkFocus.Minimum.X,
                outward.Y >= 0 ? parkFocus.Maximum.Y : parkFocus.Minimum.Y,
                outward.Z >= 0 ? parkFocus.Maximum.Z : parkFocus.Minimum.Z);
            var distance = -Vector3.Transform(front, provisional.View).Z - 1d;
            if (distance > 0 && distance < far)
            {
                near = distance;
            }
        }
        var camera = new CameraFrame(cameraPose,
            CameraLens.AuthoredOrthographic(horizontalHalfExtent, verticalHalfExtent, near, far), (float)width / height);
        var clipped = InCameraSpace(camera.ViewProjection);
        if ((near == 0 && clipped.Minimum.Z < 0) || clipped.Maximum.Z > 1)
        {
            throw new ArithmeticException("The native PNG clipping interval cannot retain all indexed geometry.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (pose.Version != poseVersion || presentation.Version != presentationVersion)
        {
            throw new InvalidOperationException("The sampled scene changed during native PNG framing.");
        }
        return new MeshNativePngCapturePlanResult(width, height, camera);

        Bounds3 InCameraSpace(Matrix4x4 transform)
        {
            if (frameCount == 1) return Measure(pose, presentation, right, up, outward, transform, cancellationToken)!;
            // Orthographic view and projection are affine. The eight corners of the trajectory's
            // projected box enclose every indexed position from every sampled frame.
            var minimum = new Vector3(float.PositiveInfinity);
            var maximum = new Vector3(float.NegativeInfinity);
            for (var corner = 0; corner < 8; corner++)
            {
                var p = Unproject(right, up, outward,
                    (corner & 1) == 0 ? bounds.Minimum.X : bounds.Maximum.X,
                    -((corner & 2) == 0 ? bounds.Minimum.Y : bounds.Maximum.Y),
                    (corner & 4) == 0 ? bounds.Minimum.Z : bounds.Maximum.Z);
                var projected = Vector3.Transform(p, transform);
                RequireFinite(projected);
                minimum = Vector3.Min(minimum, projected);
                maximum = Vector3.Max(maximum, projected);
            }
            return new Bounds3(minimum, maximum);
        }
    }

    /// <summary>Preserves the CPU float multiply/divide/truncation order without admitting an overflowed dimension.</summary>
    /// <param name="longEdge">The validated selected canvas bound.</param>
    /// <param name="shortSpan">The finite nonnegative shorter projected span.</param>
    /// <param name="longSpan">The finite positive longer projected span.</param>
    /// <returns>The original truncated shorter edge, at least one pixel.</returns>
    /// <exception cref="ArithmeticException">The original dimension arithmetic becomes non-finite.</exception>
    private static int ShortEdge(int longEdge, float shortSpan, float longSpan)
    {
        var scaled = longEdge * shortSpan / longSpan;
        if (!float.IsFinite(scaled))
        {
            throw new ArithmeticException("The native PNG projected aspect cannot be represented by the CPU dimension policy.");
        }
        return Math.Max(1, (int)scaled);
    }

    /// <summary>Fits the course in the requested view while keeping the original scene's full depth interval.</summary>
    /// <param name="course">Prepared world-space bounds of the playable course.</param>
    /// <param name="scene">Projected bounds of all visible non-sky indexed geometry.</param>
    /// <param name="right">Requested screen-right basis.</param>
    /// <param name="up">Requested screen-up basis; projected PNG bounds use screen-down Y.</param>
    /// <returns>The projected course rectangle and complete depth, or the original scene when the course projects to a point.</returns>
    private static Bounds3 ProjectParkFocus(Bounds3 course, Bounds3 scene, Vector3 right, Vector3 up)
    {
        var minimum = new Vector3(float.PositiveInfinity, float.PositiveInfinity, scene.Minimum.Z);
        var maximum = new Vector3(float.NegativeInfinity, float.NegativeInfinity, scene.Maximum.Z);
        for (var corner = 0; corner < 8; corner++)
        {
            var position = new Vector3(
                (corner & 1) == 0 ? course.Minimum.X : course.Maximum.X,
                (corner & 2) == 0 ? course.Minimum.Y : course.Maximum.Y,
                (corner & 4) == 0 ? course.Minimum.Z : course.Maximum.Z);
            var x = Vector3.Dot(position, right);
            var y = -Vector3.Dot(position, up);
            minimum.X = MathF.Min(minimum.X, x);
            minimum.Y = MathF.Min(minimum.Y, y);
            maximum.X = MathF.Max(maximum.X, x);
            maximum.Y = MathF.Max(maximum.Y, y);
        }
        RequireFinite(minimum);
        RequireFinite(maximum);
        return maximum.X - minimum.X < .001f && maximum.Y - minimum.Y < .001f
            ? scene : new Bounds3(minimum, maximum);
    }

    /// <summary>Measures only visible indexed corners, using either the exact CPU rotation or an actual shared camera matrix.</summary>
    /// <param name="pose">The borrowed current pose and exact draw identities.</param>
    /// <param name="presentation">The unchanged presentation supplying visibility and world corrections.</param>
    /// <param name="right">The CPU-derived screen-right basis.</param>
    /// <param name="up">The CPU-derived screen-up basis.</param>
    /// <param name="outward">The CPU-derived positive depth toward the eye.</param>
    /// <param name="transform">An actual view/clip matrix, or null for CPU screen-down projected coordinates.</param>
    /// <param name="cancellationToken">Cancellation checked per instance and every 4096 indices.</param>
    /// <param name="bodyFocus">When present, the detached board contributes only its depth to the projected bounds.</param>
    /// <returns>Finite projected bounds, or null without any visible triangle references.</returns>
    private static Bounds3? Measure(ScenePoseWorkspace pose, ScenePresentationWorkspace presentation,
        Vector3 right, Vector3 up, Vector3 outward, Matrix4x4? transform, CancellationToken cancellationToken,
        PsxSkaterBodyFocus? bodyFocus = null)
    {
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        var found = false;
        for (var instanceIndex = 0; instanceIndex < pose.Instances.Count; instanceIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var instance = pose.Instances[instanceIndex];
            if (!presentation.IsVisible(instance.NodeIndex) || presentation.IsSky(instance.NodeIndex))
            {
                continue;
            }
            var primitive = pose.Document.Meshes[instance.MeshIndex].Primitives[instance.PrimitiveIndex];
            var indices = primitive.Indices;
            var positions = presentation.GetWorldPositions(instanceIndex).Span;
            var correction = presentation.GetWorldCorrection(instance.NodeIndex);
            for (var index = 0; index < indices.Count; index++)
            {
                if ((index & 4095) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
                var position = Vector3.Transform(positions[indices[index]], correction);
                RequireFinite(position);
                // Match SwapYUp followed by RotatePoint, including its X/Z/Y addition order.
                var projected = transform is { } matrix ? Vector3.Transform(position, matrix) : new Vector3(
                    right.X * position.X + -right.Z * -position.Z + 0f * position.Y,
                    -up.X * position.X + up.Z * -position.Z + -up.Y * position.Y,
                    outward.X * position.X + -outward.Z * -position.Z + outward.Y * position.Y);
                RequireFinite(projected);
                if (bodyFocus is not null && bodyFocus.IsBoardVertex(primitive, indices[index]))
                {
                    minimum.Z = MathF.Min(minimum.Z, projected.Z);
                    maximum.Z = MathF.Max(maximum.Z, projected.Z);
                    continue;
                }
                minimum = Vector3.Min(minimum, projected);
                maximum = Vector3.Max(maximum, projected);
                found = true;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return found ? new Bounds3(minimum, maximum) : null;
    }

    /// <summary>Solves the rounded camera basis in double precision before storing the finite Float32 eye.</summary>
    /// <param name="right">Screen-right row of the rounded basis.</param>
    /// <param name="up">Screen-up row of the rounded basis.</param>
    /// <param name="outward">Eye-facing depth row of the rounded basis.</param>
    /// <param name="x">Projected horizontal center.</param>
    /// <param name="y">Projected vertical center in screen-up coordinates.</param>
    /// <param name="z">Depth beyond the closest referenced geometry.</param>
    /// <returns>The world-space eye retaining the requested projected center as closely as Float32 permits.</returns>
    /// <exception cref="ArithmeticException">The basis is singular or its eye cannot remain finite.</exception>
    private static Vector3 Unproject(Vector3 right, Vector3 up, Vector3 outward, double x, double y, double z)
    {
        var a = (double)right.X;
        var b = (double)right.Y;
        var c = (double)right.Z;
        var d = (double)up.X;
        var e = (double)up.Y;
        var f = (double)up.Z;
        var g = (double)outward.X;
        var h = (double)outward.Y;
        var i = (double)outward.Z;
        var determinant = a * (e * i - f * h) - b * (d * i - f * g) + c * (d * h - e * g);
        if (!double.IsFinite(determinant) || Math.Abs(determinant) < .5)
        {
            throw new ArithmeticException("The native PNG camera basis cannot be inverted.");
        }
        var eye = new Vector3((float)((x * (e * i - f * h) + y * (c * h - b * i) + z * (b * f - c * e)) / determinant),
            (float)((x * (f * g - d * i) + y * (a * i - c * g) + z * (c * d - a * f)) / determinant),
            (float)((x * (d * h - e * g) + y * (b * g - a * h) + z * (a * e - b * d)) / determinant));
        RequireFinite(eye);
        return eye;
    }

    /// <summary>Rejects unrepresentable transformed geometry and camera arithmetic before publishing a plan.</summary>
    /// <param name="value">The calculated world, projected or eye coordinates.</param>
    /// <exception cref="ArithmeticException">At least one coordinate is non-finite.</exception>
    private static void RequireFinite(Vector3 value)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
        {
            throw new ArithmeticException("Native PNG framing requires finite transformed geometry and camera coordinates.");
        }
    }
}
