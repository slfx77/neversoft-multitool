// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool.CLI;

/// <summary>One explicit perspective capture in an admitted level's original Y-up coordinates.</summary>
internal sealed record MeshRenderPerspective(Vector3 Eye, Vector3 Target, Vector3? Up,
    float Fov, float? Aspect, int Width, int Height)
{
    internal static (Option<float?> Yaw, Option<float?> Pitch) AddAngleOptions(Command command)
    {
        var yaw = new Option<float?>(ViewPose.YawOptionName)
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.cameraYawOption.Help")
        };
        var pitch = new Option<float?>(ViewPose.PitchOptionName)
        {
            Description = CliHelp.Get("CLI.Help.GlbRenderCommand.Create.cameraPitchOption.Help")
        };
        command.Options.Add(yaw);
        command.Options.Add(pitch);
        return (yaw, pitch);
    }

    internal static void ValidateFraming(MeshRenderOptions options)
    {
        if (options.Size is < 16 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(options), CliHelp.Format(CliHelp.Catalog,
                "CLI.Console.MeshRender.SizeMustBeBetween16And"));
        }
        if ((options.Azimuth is { } azimuth && !float.IsFinite(azimuth)) || !float.IsFinite(options.Elevation))
        {
            throw new ArgumentException(CliHelp.Format(CliHelp.Catalog,
                "CLI.Console.MeshRender.AzimuthAndElevationMustBeFinite"), nameof(options));
        }
    }

    internal static MeshRenderPerspective Parse(MeshRenderOptions options)
    {
        ValidatePerspectiveOptions(options);
        if (options.HasCameraAngles)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneAnglesOnly"));
        }
        if (options.CameraEye == null || options.CameraTarget == null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneCameraPair"));
        }
        if (!ViewPose.TryParseEye(options.CameraEye, out var eye, out var error))
        {
            throw new ArgumentException(error);
        }
        if (!ViewPose.TryParseEye(options.CameraTarget, out var target, out _))
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneCameraTarget"));
        }
        if (!ViewPose.TryParseSize(options.CameraSize, options.Size, out var width, out var height, out error))
        {
            throw new ArgumentException(error);
        }
        Vector3? up = null;
        if (options.CameraUp is { } hint)
        {
            if (!ViewPose.TryParseEye(hint, out var parsed, out _))
            {
                throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneCameraUp"));
            }
            up = parsed;
        }
        return new MeshRenderPerspective(eye, target, up, options.CameraFov ?? ViewPose.DefaultFovDegrees,
            options.CameraAspect, width, height);
    }

    internal static ViewPose ParseClipboardPose(MeshRenderOptions options)
    {
        ValidatePerspectiveOptions(options);
        if (options.CameraAngles is not ({ } yaw, { } pitch) || !float.IsFinite(yaw) || !float.IsFinite(pitch))
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneAnglesPair"));
        }
        if (options.CameraTarget is not null || options.CameraUp is not null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneAnglesMode"));
        }
        if (!ViewPose.TryCreate(options.CameraEye, yaw, pitch, options.CameraFov ?? ViewPose.DefaultFovDegrees,
                options.CameraSize, options.Size, out var pose, out var error) || pose is not { } copied)
        {
            throw new ArgumentException(error);
        }
        return copied;
    }

    private static void ValidatePerspectiveOptions(MeshRenderOptions options)
    {
        if (options.Azimuth.HasValue || options.ExplicitElevation || options.ObjectReview)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneCameraOrbit"));
        }
    }

    internal MeshNativePngCapturePlanResult PrepareNativeLevel(string sourceFormat)
    {
        if (sourceFormat is not (P8Ps3ParkSceneAdapter.SourceFormat or P8XenParkSceneAdapter.SourceFormat or
            ProvingGroundPs3ParkSceneAdapter.SourceFormat or ProvingGroundXenParkSceneAdapter.SourceFormat or
            ThawXenParkSceneAdapter.SourceFormat))
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneCameraOnly"));
        }
        if (Width is < 16 or > 4096 || Height is < 16 or > 4096)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.LevelCameraSize"));
        }
        if (!float.IsFinite(Fov) || Fov is < ViewPose.MinFovDegrees or > ViewPose.MaxFovDegrees)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.LevelCameraFov"));
        }

        var upright = Eye.X == Target.X && Eye.Z == Target.Z
            ? MathF.Sign(Target.Y - Eye.Y) * Vector3.UnitZ : Vector3.UnitY;
        var pose = CameraPose.LookAt(Eye, Target, Up ?? upright);
        // Inspection camera. Clipping and framing are independent of the original PS3 camera controller.
        var lens = CameraLens.AuthoredPerspective(double.DegreesToRadians(Fov), near: 0.06, aspectRatio: Aspect);
        return new MeshNativePngCapturePlanResult(Width, Height, new CameraFrame(pose, lens, (float)Width / Height));
    }
}
