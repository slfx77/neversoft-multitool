// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.CLI;

internal static class ThawWorldzoneCaptureCommand
{
    private static Dictionary<string, bool>? ParseStoryStates(string[] assignments)
    {
        if (assignments.Length == 0)
        {
            return null;
        }
        var states = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var assignment in assignments)
        {
            if (assignment.Split('=') is [var flag, var value] && flag.Length > 0 &&
                flag.All(c => char.IsAsciiLetterOrDigit(c) || c == '_'))
            {
                var visible = value.Equals("visible", StringComparison.OrdinalIgnoreCase);
                if ((visible || value.Equals("hidden", StringComparison.OrdinalIgnoreCase)) &&
                    states.TryAdd(Ps2WorldzoneGeometryWriter.StoryStateIdPrefix + flag.ToLowerInvariant(), visible))
                {
                    continue;
                }
            }
            throw new ArgumentException(CliHelp.Format("CLI.Console.MeshRender.WorldzoneStateInvalid", assignment));
        }
        return states;
    }

    internal static ThawWorldzonePerspective? GetCamera(MeshRenderOptions options)
    {
        if (!options.HasCamera)
        {
            if (options.SkyBackground)
            {
                throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneSkyPerspective"));
            }
            return null;
        }
        if (options.Azimuth.HasValue || options.ExplicitElevation || options.ObjectReview)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneCameraOrbit"));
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
        return new ThawWorldzonePerspective(eye, target, options.CameraFov ?? ViewPose.DefaultFovDegrees,
            width, height, upHint: up, projectionAspect: options.CameraAspect);
    }

    /// <summary>Captures the original PAK or one exact nested occurrence with its owner-relative texture dictionaries.</summary>
    internal static async Task RenderAsync(MeshRenderOptions options, Action<string> publish, TextWriter output,
        CancellationToken token)
    {
        if (options.TexturePath != null || options.DdxPath != null || options.DdmTexturePath != null ||
            options.AnimationPath != null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneOwnsInputs"));
        }
        if (!MeshCommand.TryParseWorldzoneTimeOfDay(options.WorldzoneTime ?? "day", out var timeOfDay))
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneTime"));
        }
        var camera = GetCamera(options);
        var states = ParseStoryStates(options.WorldzoneStates);
        var milliseconds = Math.Round((options.AnimationTimeSeconds ?? 0) * 1000d, MidpointRounding.AwayFromZero);
        if (milliseconds > uint.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(options), CliHelp.Get("CLI.Console.MeshRender.WorldzoneClockRange"));
        }
        var input = Path.GetFullPath(options.Input);
        AssetSource source = new FileSystemAssetSource(input);
        MeshRenderArchiveInput? archive = null;
        if (options.EntryPath is { } entry)
        {
            archive = MeshRenderArchiveInput.Open(input, entry, CliHelp.Catalog, token);
            source = archive.Source;
        }
        Ps2WorldzonePreparedScene scene;
        try
        {
            scene = new Ps2WorldzoneNativeSource(source).Prepare(timeOfDay, 1, states, options.SkyBackground, token);
            if (states is not null)
            {
                foreach (var key in states.Keys)
                {
                    if (!scene.StoryStateIds.Contains(key, StringComparer.Ordinal))
                    {
                        throw new ArgumentException(CliHelp.Format("CLI.Console.MeshRender.WorldzoneStateUnknown",
                            key[Ps2WorldzoneGeometryWriter.StoryStateIdPrefix.Length..]));
                    }
                }
            }
            if (options.SkyBackground && scene.Sky is null)
            {
                throw new InvalidDataException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneSkyUnavailable"));
            }
        }
        catch (Exception failure)
        {
            if (archive != null)
            {
                try
                {
                    await archive.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    failure.Data[MeshExportCliOptions.PendingRetirementDataKey] = archive;
                    failure.Data["WorldzoneCapture.CleanupFailure"] = cleanup;
                }
            }
            throw;
        }
        if (archive != null)
        {
            try
            {
                await archive.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanup)
            {
                cleanup.Data[MeshExportCliOptions.PendingRetirementDataKey] = archive;
                throw;
            }
        }
        var directory = options.Output is { } destination ? Path.GetFullPath(destination) : Path.GetDirectoryName(input)!;
        var missing = ThawWorldzonePngCapture.Write(scene, directory, options.GetOutputStem(scene.SourceName),
            [input, source is FileSystemAssetSource ? scene.Sky?.SourceName : null],
            options.Size, options.Azimuth, options.Elevation, options.ObjectReview, publish, token, camera, options.SkyBackground,
            (uint)milliseconds);
        await output.WriteLineAsync(CliHelp.Format(CliHelp.Catalog, "CLI.Console.MeshRender.WorldzoneDraws",
            scene.Draws.Count, missing)).ConfigureAwait(false);
    }
}
