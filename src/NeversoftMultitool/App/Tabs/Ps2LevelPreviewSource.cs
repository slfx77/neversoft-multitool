// SPDX-License-Identifier: 0BSD

using System.Diagnostics;
using System.Numerics;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Presentation;

namespace NeversoftMultitool;

/// <summary>Ordered PS2 raster input with framing bounds in the original game units.</summary>
internal sealed record Ps2LevelPreviewSource(Ps2RasterFrameSource Scene, Bounds3 Bounds,
    Func<CancellationToken, ModelDocument> ReadCompatibilityDocument)
{
    internal static MeshPreviewResult? TryPrepareThaw(MeshFileEntry entry, AssetSource? preparationSource,
        WorldzoneTimeOfDay timeOfDay, float coordinateScale, IReadOnlyDictionary<string, bool>? visibility,
        bool includeLevelObjects, bool includeCollisionOverlay, string? texturePath,
        Func<CancellationToken, ModelDocument> readCompatibilityDocument, CancellationToken token)
    {
        if (!entry.IsPakWorldzone || (preparationSource is not null && !ReferenceEquals(preparationSource, entry.Source)) ||
            texturePath is not null ||
            (!includeLevelObjects && entry.HasSupportedLevelObjectCompanion) ||
            (includeCollisionOverlay && entry.HasSupportedCollisionOverlayCompanion))
        {
            return null;
        }

        try
        {
            var native = new Ps2WorldzoneNativeSource(entry.Source);
            var prepared = native.Prepare(timeOfDay, coordinateScale, visibility,
                includeSkyBackground: true, token: token);
            var bounds = MeasureBounds(prepared, token);
            if (bounds.Radius == 0)
            {
                return null;
            }

            var scene = new ThawWorldzoneGpuScene(prepared, skyBackground: prepared.Sky is not null, token: token);
            token.ThrowIfCancellationRequested();
            var triangles = prepared.Draws.Sum(static draw => draw.Indices.Length / 3);
            return new MeshPreviewResult(null, triangles, prepared.VisibilityGroups, null,
                $"{entry.FormatDisplay} | {triangles:N0} triangles")
            {
                Ps2Level = new Ps2LevelPreviewSource(new Ps2RasterFrameSource(scene), bounds, readCompatibilityDocument)
            };
        }
        catch (Exception error) when (error is (IOException or InvalidDataException or UnauthorizedAccessException
                                          or ArgumentException or OverflowException or NotSupportedException) &&
                                      ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            token.ThrowIfCancellationRequested();
            Debug.WriteLine($"Native WorldZone preparation declined: {error.Message}");
            return null;
        }
    }

    internal static MeshPreviewResult? TryPrepareFoundry(MeshFileEntry entry, ModelDocument document,
        string sourceIdentity, CancellationToken token)
    {
        if (document.NativeSource is not RenderWareBspNativeSource)
            return null;

        try
        {
            if (!RwBspNativeScene.TryPrepare(document, sourceIdentity, out var prepared, out var reason, token))
            {
                Debug.WriteLine($"Native Foundry preparation declined: {reason}");
                return null;
            }

            var scene = new RwBspGpuScene(prepared, token);
            if (scene.Bounds.Radius == 0)
                return null;

            var source = new Ps2RasterFrameSource(scene);
            var triangles = prepared.Batches.Sum(static batch => batch.TriangleCorners.Length / 3)
                            + prepared.StartupDraws.Sum(static draw => draw.TriangleIndices.Length / 3);
            return new MeshPreviewResult(null, triangles, document.VisibilityGroups.ToArray(), null,
                $"{entry.FormatDisplay} | {triangles:N0} triangles")
            {
                Ps2Level = new Ps2LevelPreviewSource(source, scene.Bounds, _ => document),
                SourceDocument = document
            };
        }
        catch (Exception error) when (error is (IOException or InvalidDataException or UnauthorizedAccessException
                                          or ArgumentException or OverflowException or NotSupportedException) &&
                                      ArchiveFileSystem.IsUnmarkedInputFailure(error))
        {
            token.ThrowIfCancellationRequested();
            Debug.WriteLine($"Native Foundry preparation declined: {error.Message}");
            return null;
        }
    }

    private static Bounds3 MeasureBounds(Ps2WorldzonePreparedScene scene, CancellationToken token)
    {
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var draw in scene.Draws)
        {
            token.ThrowIfCancellationRequested();
            if (draw.Billboard is { } billboard)
            {
                IncludeBillboard(billboard, draw.Transform, scene.CoordinateScale, ref minimum, ref maximum);
                continue;
            }

            var vertices = draw.Vertices.Span;
            var indices = draw.Indices.Span;
            for (var index = 0; index < indices.Length; index++)
            {
                if ((index & 2047) == 0)
                {
                    token.ThrowIfCancellationRequested();
                }

                var position = Vector3.Transform(vertices[indices[index]].Position, draw.Transform);
                Include(position / scene.CoordinateScale, ref minimum, ref maximum);
            }
        }

        return new Bounds3(minimum, maximum);
    }

    private static void IncludeBillboard(Ps2BillboardDescriptor billboard, Matrix4x4 transform, float coordinateScale,
        ref Vector3 minimum, ref Vector3 maximum)
    {
        // Enclose the camera-dependent corners around the original anchor for any view direction.
        var scale = Vector3.TransformNormal(Vector3.UnitX, transform).Length();
        var axisLength = billboard.Kind == Ps2BillboardKind.ScreenAligned ? 1f :
            Math.Max(1f, (Vector3.TransformNormal(billboard.Axis, transform) / scale).Length());
        var size = Vector2.Abs(billboard.Size);
        var pivot = Vector3.Abs(billboard.PivotLocal);
        var reach = (size.X + size.Y + pivot.X + pivot.Y + pivot.Z) * axisLength * (scale / coordinateScale);
        var center = Vector3.Transform(billboard.Anchor, transform) / coordinateScale;
        var extent = new Vector3(reach);
        Include(center - extent, ref minimum, ref maximum);
        Include(center + extent, ref minimum, ref maximum);
    }

    private static void Include(Vector3 point, ref Vector3 minimum, ref Vector3 maximum)
    {
        if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Z))
        {
            throw new InvalidDataException("The selected WorldZone has nonfinite framing geometry.");
        }

        minimum = Vector3.Min(minimum, point);
        maximum = Vector3.Max(maximum, point);
    }
}
