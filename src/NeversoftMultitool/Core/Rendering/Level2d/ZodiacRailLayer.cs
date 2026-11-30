// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Maps;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>Projects the paired original executable's authored rail records onto a Zodiac park map.</summary>
internal static class ZodiacRailLayer
{
    private const int MaxProgramBytes = 16 * 1024 * 1024;
    private static readonly Vector4 UngatedRail = new(0, 232 / 255f, 1, 1);
    private static readonly Vector4 GatedRail = new(1, 156 / 255f, 34 / 255f, 1);

    internal static MapLayer? TryLoad(AssetSource source, ZodiacScene.Scene scene, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (source is not ArchiveAssetSource { Backend.ArchivePath: { } archivePath } ||
            Path.GetDirectoryName(archivePath) is not { } directory)
        {
            return null;
        }

        try
        {
            var path = Path.Combine(directory, "Tony Hawk 4.prc");
            if (!File.Exists(path) && Path.GetFileName(directory).Equals("TonyHawk-THSL", StringComparison.OrdinalIgnoreCase)
                && Path.GetDirectoryName(directory) is { } installRoot)
            {
                path = Path.Combine(installRoot, "Tony Hawk 4.prc");
            }

            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length is <= 0 or > MaxProgramBytes)
            {
                return null;
            }

            var data = new byte[(int)input.Length];
            for (var offset = 0; offset < data.Length;)
            {
                token.ThrowIfCancellationRequested();
                var count = Math.Min(64 * 1024, data.Length - offset);
                input.ReadExactly(data.AsSpan(offset, count));
                offset += count;
            }
            token.ThrowIfCancellationRequested();
            if (input.ReadByte() >= 0)
            {
                return null;
            }

            var native = ZodiacNativeData.Parse(data, token);
            var name = Path.GetFileNameWithoutExtension(source.EntryName);
            var profile = ZodiacProjection.ReadProfiles(native.ArmImage, token)
                .FirstOrDefault(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (profile is null || scene.Width != profile.ImageWidth || scene.Height != profile.ImageHeight ||
                !ZodiacProjection.MatchesSceneRevision(profile, scene.Data))
            {
                return null;
            }

            var level = native.Levels[profile.Index];
            return Create(profile, level.Rails, token);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
                                      InvalidDataException or NotSupportedException)
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static MapLayer Create(ZodiacProjection.Profile profile, IReadOnlyList<ZodiacNativeData.Rail> rails,
        CancellationToken token)
    {
        var shapes = new List<MapShape>(rails.Count);
        foreach (var rail in rails)
        {
            token.ThrowIfCancellationRequested();
            var start = profile.ProjectRaw(rail.P0);
            var end = profile.ProjectRaw(rail.P1);
            var color = rail.Flags >> 8 == 0 ? UngatedRail : GatedRail;
            if (rail.Kind == "line")
            {
                shapes.Add(new MapShape(MapShapeKind.Polyline,
                    [new MapPoint(start.ImageX, start.ImageY), new MapPoint(end.ImageX, end.ImageY)], color,
                    strokeWidth: 2));
            }
            else
            {
                shapes.Add(Endpoint(start, color));
                shapes.Add(Endpoint(end, color));
            }
        }

        return new MapLayer("nmt.zodiac.rails", "Authored rails", [], shapes, visible: false);
    }

    private static MapShape Endpoint(ZodiacProjection.ProjectedPoint point, Vector4 color)
    {
        const int radius = 3;
        return new MapShape(MapShapeKind.Ellipse,
            [new MapPoint(point.ImageX - radius, point.ImageY - radius),
                new MapPoint(point.ImageX + radius, point.ImageY + radius)], color, strokeWidth: 2);
    }
}
