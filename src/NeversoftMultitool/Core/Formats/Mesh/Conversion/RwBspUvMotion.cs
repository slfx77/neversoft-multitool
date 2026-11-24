using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal enum RwBspUvMode { Stationary, Clock, CameraOrientation }

/// <summary>UV offsets added by the WORLD instancer to its original slot-zero coordinates.</summary>
internal sealed record RwBspUvMotion(RwBspUvMode Mode, Vector4 Parameters0, Vector4 Parameters1)
{
    internal static readonly RwBspUvMotion Stationary = new(RwBspUvMode.Stationary, default, default);

    internal static RwBspUvMotion? Read(RwNeversoftPassTexture? texture)
    {
        if (texture is null || texture.AnimationFlags == 0) return Stationary;
        if (!Finite(texture.Parameters0) || !Finite(texture.Parameters1)) return null;
        return texture.AnimationFlags switch
        {
            1 => new(RwBspUvMode.Clock, texture.Parameters0, texture.Parameters1),
            0x81 => new(RwBspUvMode.CameraOrientation, texture.Parameters0, texture.Parameters1),
            _ => null
        };
    }

    /// <summary>Uses the game's millisecond clock and the camera's forward vector in original RenderWare axes.</summary>
    internal Vector2 Evaluate(int timeMilliseconds, Vector3 sourceCameraForward)
    {
        if (Mode == RwBspUvMode.Stationary) return Vector2.Zero;
        if (Mode == RwBspUvMode.CameraOrientation)
        {
            // 12B190 reads the frame's 'at' axis. 12B2B8 scales its yaw and pitch by the first two values.
            var x = sourceCameraForward.X;
            var y = sourceCameraForward.Y;
            var z = sourceCameraForward.Z;
            if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || sourceCameraForward == Vector3.Zero)
                throw new ArgumentOutOfRangeException(nameof(sourceCameraForward));
            return new(MathF.Atan2(x, z) / MathF.PI * Parameters0.X,
                MathF.Atan2(y, MathF.Sqrt(x * x + z * z)) / MathF.PI * Parameters0.Y);
        }

        // 12B31C..12B400. Every admitted clock-animated Foundry texture repeats in both axes.
        // Integral offset removal is sampling-equivalent for repeat, including negative scroll.
        var seconds = timeMilliseconds / 1000f;
        return new(ClockOffset(seconds, Parameters0.X, Parameters0.Z, Parameters1.X, Parameters1.Z),
            ClockOffset(seconds, Parameters0.Y, Parameters0.W, Parameters1.Y, Parameters1.W));
    }

    private static float ClockOffset(float seconds, float speed, float amplitude, float phase, float frequency)
    {
        var angle = (seconds + phase) * 360f * frequency * (MathF.PI / 180f);
        var value = seconds * speed + amplitude * MathF.Sin(angle);
        return MathF.Abs(value) > 1 ? value - MathF.Truncate(value) : value;
    }

    private static bool Finite(Vector4 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) &&
        float.IsFinite(v.Z) && float.IsFinite(v.W);
}
