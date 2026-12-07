// SPDX-License-Identifier: 0BSD

using System.Numerics;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.CLI;

/// <summary>The synthetic camera input of the orbit phase: a steady turn around the view's pivot.</summary>
/// <remarks>
///     The pose depends only on the starting pose, the pivot, the up axis and the elapsed time, so the turn is the
///     same however often frames are drawn. Distance to the pivot and height along the up axis do not change.
/// </remarks>
internal static class ViewerTimingOrbit
{
    /// <summary>The turn rate, in radians per second: one full turn every eight seconds.</summary>
    internal const double RadiansPerSecond = Math.PI / 4;

    /// <summary>Turns the starting pose around the pivot by the angle the elapsed time gives.</summary>
    /// <param name="start">The camera pose when the orbit began.</param>
    /// <param name="pivot">The point the camera turns around, in the same document coordinates.</param>
    /// <param name="up">The world axis the camera turns about; its length does not matter.</param>
    /// <param name="elapsedSeconds">The time since the orbit began.</param>
    /// <returns>The turned pose; at zero seconds it equals the starting pose.</returns>
    /// <exception cref="ArgumentNullException">The starting pose is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The time is not finite, or the up axis is zero or not finite.</exception>
    internal static CameraPose PoseAt(CameraPose start, Vector3 pivot, Vector3 up, double elapsedSeconds)
    {
        ArgumentNullException.ThrowIfNull(start);
        if (!double.IsFinite(elapsedSeconds))
        {
            throw new ArgumentOutOfRangeException(nameof(elapsedSeconds));
        }

        var length = up.Length();
        if (!float.IsFinite(length) || length <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(up));
        }

        // Reduce in double precision first so long runs keep the same angle step.
        var angle = (float)Math.IEEERemainder(elapsedSeconds * RadiansPerSecond, 2 * Math.PI);
        var turn = Quaternion.CreateFromAxisAngle(up / length, angle);
        var eye = pivot + Vector3.Transform(start.Position - pivot, turn);
        return new CameraPose(eye, Vector3.Transform(start.Forward, turn), Vector3.Transform(start.Up, turn));
    }
}
