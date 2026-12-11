// SPDX-License-Identifier: 0BSD
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Rendering;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Presentation;
using Slfx77.Multitool.WinUI.Direct3D12.Scenes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool;

/// <summary>Prepares native thumbnail inputs and camera requests under the producer's retained outer ownership.</summary>
internal static class MeshBrowserThumbnailCapture
{
    internal delegate bool TryFramePortrait(ScenePoseWorkspace pose, Bounds3 bounds, float aspect,
        out CameraFrame? frame, CancellationToken token);

    /// <summary>Composes admitted placements through Shared's composer before transferring any native capture input.</summary>
    /// <param name="prepared">The original parsed document with compatibility encoding disabled.</param>
    /// <param name="entry">The exact source-bearing catalog row.</param>
    /// <param name="owner">The retained catalog supplying generation and cancellation authority.</param>
    /// <param name="inputs">The outer root retained through composition and subsequent native retirement.</param>
    /// <param name="token">Cancels source admission and composition.</param>
    /// <returns>A source-coordinate document including mesh-local offsets, or an explicit capability limitation.</returns>
    [SuppressMessage("Reliability", "CA2000",
        Justification = "The finally block disposes the admitted source or the untransferred child lease.")]
    internal static async Task<(SharedModelDocument? Scene, string? Reason)> PreparePlacedSceneAsync(
        MeshPreviewResult prepared, MeshFileEntry entry, ExploreSourceLifetime owner, MediaInputOwner inputs,
        CancellationToken token)
    {
        if (prepared.SourceDocument is not { } document ||
            MeshConverterTabFileConverter.GetNativeSourceIdentity(entry) is not { } identity)
        {
            return (null, null);
        }
        var lease = inputs.AcquireLease();
        DdmWorldDocumentSource? source = null;
        try
        {
            if (!DdmWorldDocumentSource.TryCreateSourceNative(document, identity, owner.Snapshot.Generation, lease,
                    out source, out var reason, owner.Snapshot.CancellationToken, token))
            {
                return (null, reason);
            }
            return (await source.ComposeDefaultSceneAsync(token).ConfigureAwait(false), null);
        }
        finally
        {
            // This child is never the final input releaser: the tracked outer root remains held through capture.
            if (source is not null)
            {
                await source.DisposeAsync().ConfigureAwait(false);
            }
            else
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Transfers a nonfinal child lease only after scene validation, inside the native acquisition factory.</summary>
    /// <param name="scene">Prepared immutable scene from the existing admitted format adapter.</param>
    /// <param name="inputs">Outer root retained until proven native retirement.</param>
    /// <param name="colorDomain">Target required by the prepared scene's draw route.</param>
    /// <param name="sourceCoordinates">Whether composed placements retain the world presenter's source coordinate policy.</param>
    /// <param name="drawRouteFactory">Optional resource-free application shader factory retained without invocation.</param>
    /// <param name="schedule">Optional original transparent queue bound to the exact composition.</param>
    /// <param name="textures">Optional exact base/detail uses requiring authored filtering.</param>
    /// <param name="displayBlends">Materials whose source blend mode operates in display space.</param>
    /// <param name="token">Current native acquisition cancellation.</param>
    /// <returns>A native input owning the child lease; the outer root retains cleanup responsibility.</returns>
    internal static async Task<NativeSceneInput> AcquireAsync(SharedModelDocument scene, MediaInputOwner inputs,
        NativeSceneColorDomain colorDomain, bool sourceCoordinates, Func<INativeSceneDrawRoute>? drawRouteFactory,
        NativeSceneDrawSchedule? schedule, NativeSceneTextureDeclarations? textures, NativeSceneDisplayBlends? displayBlends,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var lease = inputs.AcquireLease();
        try
        {
            if (sourceCoordinates)
            {
                return drawRouteFactory is null
                    ? NativeSceneInput.CreateInSourceCoordinates(scene, scene.DefaultSceneIndex, lease)
                    : NativeSceneInput.CreateInSourceCoordinates(scene, drawRouteFactory, scene.DefaultSceneIndex,
                        colorDomain, lease, schedule, NativeSceneDepthFormat.D24UnormS8, textures);
            }
            return new NativeSceneInput(scene, scene.DefaultSceneIndex, lease)
            {
                DrawRouteFactory = drawRouteFactory,
                ColorDomain = colorDomain,
                ApplicationTextures = textures,
                DisplayBlends = displayBlends
            };
        }
        catch
        {
            // The outer root is still held, so releasing this unclaimed child cannot retire the source.
            await lease.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Captures a display-space scene over black and over white and recovers its coverage.</summary>
    /// <param name="capture">Captures the same view over the given opaque linear background.</param>
    /// <returns>The picture with a transparent background; see <see cref="DisplayMatte" />.</returns>
    internal static async Task<DecodedImage> CaptureMatteAsync(Func<Vector3, Task<DecodedImage>> capture)
    {
        var onBlack = await capture(Vector3.Zero).ConfigureAwait(false);
        var onWhite = await capture(Vector3.One).ConfigureAwait(false);
        return new DecodedImage(onBlack.Width, onBlack.Height,
            DisplayMatte.Combine(onBlack.Pixels.Span, onWhite.Pixels.Span));
    }

    /// <summary>Frames model artwork with explicit native preparation and allocation bounds.</summary>
    /// <param name="pixels">Bounded square image extent.</param>
    /// <param name="front">The admitted source family's normalized front; other static routes retain negative Z.</param>
    /// <param name="clipTime">Time in the selected original clip, or null for rest geometry.</param>
    /// <param name="framePortrait">Optional camera fitted to the selected character's source geometry.</param>
    /// <param name="levelOverview">Frames a level overview from above at an isometric angle.</param>
    /// <param name="courseOpening">Perspective thumbnail of the original polygon course's opening stretch.</param>
    /// <param name="ndsLevel">DS level whose solid collision surfaces can frame the park.</param>
    /// <param name="colorDomain">Target required by the prepared scene's draw route.</param>
    /// <param name="sourceDdm">Whether the source program requires integer D24.</param>
    /// <param name="scheduleDigest">The exact declared transparent queue identity.</param>
    /// <param name="textureDigest">The exact selected base/detail binding identity.</param>
    /// <param name="displayBlendsDigest">Identity of the materials using display-space blending.</param>
    /// <param name="background">Retained authored linear framebuffer clear, or the existing artwork background.</param>
    /// <param name="requireHeadFrame">Requires a camera fitted to the sampled skater head.</param>
    /// <param name="openingParkCamera">The inspection frame anchored at an original enclosed park restart.</param>
    /// <returns>A square model-artwork request framed at the sampled pose.</returns>
    internal static NativeSceneCaptureRequest CreateRequest(int pixels, Vector3 front, double? clipTime,
        TryFramePortrait? framePortrait, bool levelOverview, GbaDhjCourseGalleryFrame? courseOpening,
        NdsLevelNativeSource? ndsLevel, NativeSceneColorDomain colorDomain, bool sourceDdm,
        string? scheduleDigest, string? textureDigest, string? displayBlendsDigest, Vector3? background, bool requireHeadFrame,
        CameraFrame? openingParkCamera)
    {
        CameraFrame? skaterFrame = null;
        var portrait = framePortrait is not null;
        var opaqueOutput = colorDomain == NativeSceneColorDomain.DisplaySrgbOpaque || displayBlendsDigest is not null;
        // Camera, light, background and limits come from the tile style every application shares.
        var subject = levelOverview || ndsLevel is not null ? NativeSceneThumbnailSubject.Level
            : portrait ? NativeSceneThumbnailSubject.Character : NativeSceneThumbnailSubject.Object;
        // These sources are neutral at 128, so a figure keeps the style's light direction at their own intensities.
        var appearance = NativeSceneThumbnailStyle.Appearance(subject, Vector3.UnitZ, Vector3.UnitY, background,
            MeshPreviewLighting.KeyIntensity, MeshPreviewLighting.Fill);
        Func<ScenePoseWorkspace, CancellationToken, Bounds3?>? measureBounds = null;
        if (ndsLevel?.ParkBounds is { } park)
        {
            measureBounds = (_, _) => park;
        }
        else if (framePortrait is not null)
        {
            measureBounds = (pose, token) =>
            {
                var bounds = ScenePoseBounds.Measure(pose, cancellationToken: token);
                if (bounds is not null)
                {
                    var framed = framePortrait(pose, bounds, 1f, out skaterFrame, token);
                    if (requireHeadFrame && !framed)
                    {
                        throw new InvalidDataException("The portrait camera could not frame this PSP skater's head.");
                    }
                }
                return bounds;
            };
        }
        return new NativeSceneCaptureRequest(pixels, pixels, appearance)
        {
            BackgroundAlpha = portrait || opaqueOutput ? 1 : 0,
            IgnoreOutputAlpha = opaqueOutput,
            ColorDomain = colorDomain,
            DepthFormat = sourceDdm ? NativeSceneDepthFormat.D24UnormS8 : NativeSceneDepthFormat.D32Float,
            DrawScheduleDigest = scheduleDigest,
            ApplicationTextureDigest = textureDigest,
            DisplayBlendsDigest = displayBlendsDigest,
            ClipIndex = clipTime.HasValue ? 0 : null,
            TimeSeconds = clipTime.GetValueOrDefault(),
            LoopClip = false,
            MeasureBounds = measureBounds,
            FrameCamera = (bounds, aspect) =>
            {
                if (bounds is null)
                {
                    throw new InvalidDataException("The model has no frameable geometry.");
                }
                if (courseOpening is not null)
                {
                    return courseOpening.Create(bounds, aspect);
                }
                if (openingParkCamera is { } inside)
                {
                    return new CameraFrame(inside.Pose, inside.Lens, aspect);
                }
                return subject == NativeSceneThumbnailSubject.Level || skaterFrame is null
                    ? NativeSceneThumbnailStyle.Frame(subject, bounds, front, Vector3.UnitY, aspect)
                    : skaterFrame;
            },
            Preparation = NativeSceneThumbnailStyle.Preparation,
            // The PS2 skin route transforms source normals even in its rest pose. The renderer
            // allocates that workspace only for routes that use it.
            Limits = NativeSceneThumbnailStyle.Limits,
            MaximumTargetBytes = NativeSceneThumbnailStyle.MaximumTargetBytes,
            MaximumReadbackBytes = NativeSceneThumbnailStyle.MaximumReadbackBytes
        };
    }
}
