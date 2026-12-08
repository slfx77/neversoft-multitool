// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The frame rule a decoded PSX clip is written with: where its keys sit, how they are read between ticks, and
///     how long the clip lasts. The rotation and translation channel writers and the clip record all read it here,
///     so they cannot disagree.
/// </summary>
internal static class PsxClipFrames
{
    /// <summary>The rate keys are placed at: the requested one, or the engine's 30 Hz game tick.</summary>
    /// <param name="options">The clip's emission options.</param>
    /// <returns>A positive finite rate in frames per second.</returns>
    internal static float Rate(PsxAnimationOptions options)
    {
        return float.IsFinite(options.Fps) && options.Fps > 0f ? options.Fps : PsxAnimationBank.DefaultPreviewFps;
    }

    /// <summary>Step for the PlayStation engine's whole frames; Linear only where playback was not read.</summary>
    /// <param name="options">The clip's emission options.</param>
    /// <returns>The interpolation every channel of the clip is written with.</returns>
    internal static ModelAnimationInterpolation KeyInterpolation(PsxAnimationOptions options)
    {
        return options.FramePlayback == PsxFramePlayback.WholeFrames
            ? ModelAnimationInterpolation.Step
            : ModelAnimationInterpolation.Linear;
    }

    /// <summary>
    ///     The clip's whole-frame length, or null when its keys are interpolated and the last key ends it. A clip of
    ///     one frame is a still: it has no frame to step to, so no writer is given a length to loop.
    /// </summary>
    /// <param name="animation">The decoded clip; its frame count is the engine's <c>mNumFrames</c>.</param>
    /// <param name="options">The clip's emission options.</param>
    /// <returns>The record set on the model animation that receives the clip's channels.</returns>
    internal static ModelAnimationWholeFrames? Describe(PsxAnimation animation, PsxAnimationOptions options)
    {
        return options.FramePlayback == PsxFramePlayback.WholeFrames && animation.FrameCount > 1
            ? new ModelAnimationWholeFrames(animation.FrameCount, Rate(options))
            : null;
    }

    /// <summary>
    ///     The options a parsed file's clips are written with, whichever path placed them: the file's own clips or a
    ///     level's traffic. Only a file the PlayStation engine plays keeps whole frames, because only that engine's
    ///     playback was read (owner, December 8, 2026: the ports stay interpolated until theirs is read). These keep
    ///     interpolated keys whatever the caller passed: a file the N-Gage port plays (a member of an N-Gage archive,
    ///     or an N-Gage startup scene); a file whose disc or install holds a console port's executable (Dreamcast,
    ///     Xbox or Windows); and a file with no executable in the folders searched, which is not known to be a
    ///     PlayStation file, because the ports read the same PSX files. Spider-Man 2's 2001-8-15 PAL image keeps whole
    ///     frames at its own rate (<see cref="PalClockFramesPerSecond" />).
    /// </summary>
    /// <param name="options">The options the caller passed, or the defaults.</param>
    /// <param name="request">The parse the clips belong to.</param>
    /// <returns>The options to write the clips with.</returns>
    internal static PsxAnimationOptions ForRequest(PsxAnimationOptions options, MeshImportRequest request)
    {
        if (options.FramePlayback == PsxFramePlayback.Interpolated)
        {
            return options;
        }

        if (request.NgageStartupSelection is not null
            || request.Source is ArchiveAssetSource { Backend.Type: ArchiveAssetType.Dtrz }
            || PsxEngineProfileResolver.FindExecutableKind(request.Source, request.CancellationToken)
            != PsxEngineExecutable.PlayStation)
        {
            return options with { FramePlayback = PsxFramePlayback.Interpolated };
        }

        return PsxEngineProfileResolver.Resolve(request.Source, request.CancellationToken).SurfaceEffectVariant ==
               PsxSurfaceEffectVariant.GateSixPalClock
            ? options with { Fps = PalClockFramesPerSecond }
            : options;
    }

    /// <summary>
    ///     The whole-frame rate of Spider-Man 2's 2001-8-15 PAL image (SLES_036.23), on the same nominal 60 vblanks a
    ///     second as every other build's 30 Hz. Its display runs on NTSC timing (GetVideoMode always returns 0), its
    ///     vblank callback adds 307/256 Xblanks a vblank, and its frame step multiplies the speed by 6/5, so a clip
    ///     advances 12071675/16777216 frames a vblank: about 43.17 frames a second, with the NTSC discs' clip data
    ///     (docs/formats/psx-animation.md). Every stored frame is held for one step of that rate.
    /// </summary>
    internal const float PalClockFramesPerSecond = 60f * 12071675f / 16777216f;
}
