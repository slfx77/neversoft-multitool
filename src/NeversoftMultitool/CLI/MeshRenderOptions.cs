// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;

namespace NeversoftMultitool.CLI;

/// <summary>One capture request with its original source, selected animation and view.</summary>
internal sealed record MeshRenderOptions(string Input, string? Output, int Size, float? Azimuth,
    float Elevation, string? Preset, string? TexturePath, string? DdxPath, string? DdmTexturePath)
{
    internal bool IsWorldzone => LevelName is null && SkaterId is null &&
        MeshTypeDetector.IsWorldzoneCandidate(EntryPath ?? Input);

    /// <summary>Exact archive-relative path, or null to retain loose-file input.</summary>
    internal string? EntryPath { get; init; }
    internal string? LevelName { get; init; }
    internal bool IncludeLevelObjects { get; init; } = true;
    internal bool IncludeCollisionOverlay { get; init; }
    internal string? SkaterId { get; init; }
    internal int? NdsActionIndex { get; init; }
    internal string? AnimationPath { get; init; }
    internal float? AnimationTimeSeconds { get; init; }
    internal string? WorldzoneTime { get; init; }
    internal string[] WorldzoneStates { get; init; } = [];
    internal string? WorldzonePixel { get; init; }
    internal bool SkyBackground { get; init; }
    internal string? CameraEye { get; init; }
    internal string? CameraTarget { get; init; }
    internal string? CameraUp { get; init; }
    internal float? CameraAspect { get; init; }
    internal float? CameraFov { get; init; }
    internal string? CameraSize { get; init; }
    internal (float? Yaw, float? Pitch) CameraAngles { get; init; }
    internal MeshRenderPerspective? NativeCamera { get; init; }
    internal bool ExplicitElevation { get; init; }
    internal bool HasCamera => CameraEye != null || CameraTarget != null || CameraUp != null || CameraAspect.HasValue ||
        CameraFov.HasValue || CameraSize != null || HasCameraAngles;
    internal bool HasCameraAngles => CameraAngles.Yaw.HasValue || CameraAngles.Pitch.HasValue;
    internal bool ObjectReview => string.Equals(Preset, "object-review", StringComparison.OrdinalIgnoreCase);

    /// <summary>Names captures using the selected source and, when applicable, its action index.</summary>
    internal string GetOutputStem(string sourceName)
    {
        var stem = MeshTypeDetector.GetStem(sourceName);
        if (NdsActionIndex is { } index)
        {
            return FormattableString.Invariant($"{stem}_clip_{index:D3}");
        }

        return LevelName is not null && Path.GetExtension(Input).Equals(".gba", StringComparison.OrdinalIgnoreCase)
            ? $"{Path.GetFileNameWithoutExtension(Input)}_{stem}"
            : stem;
    }

    /// <summary>Samples the original registered roster idle at the gallery pose, or an explicit SKA at its start.</summary>
    internal float ResolveDffPoseTime(double? duration)
    {
        var defaultTime = SkaterId is not null && AnimationPath is null ? (float)DffPs2SkinSceneAdapter.SkaterIdleThumbnailSeconds : 0;
        return ResolvePoseTime(duration, defaultTime);
    }

    internal float ResolveRosterPoseTime(double? duration) => ResolvePoseTime(duration, 0);

    private float ResolvePoseTime(double? duration, float defaultTime)
    {
        var time = AnimationTimeSeconds ?? defaultTime;
        if (duration is not { } end || !double.IsFinite(end) || !float.IsFinite(time) || time < 0 || time > end)
        {
            throw new ArgumentOutOfRangeException(nameof(AnimationTimeSeconds), CliHelp.Get("CLI.Console.MeshRender.TimeOutsideClip"));
        }
        return time;
    }
}
