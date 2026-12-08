// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>How the engine that plays a decoded PSX clip moves from one stored frame to the next.</summary>
public enum PsxFramePlayback
{
    /// <summary>
    ///     The PlayStation engine. Frame k is never blended with frame k + 1: <c>CSuper::UpdateFrame</c> keeps a 16.16
    ///     accumulator but stores only the whole frame, <c>mFrame = f &gt;&gt; 16</c>, and a cycling clip wraps to
    ///     frame 0 when that reaches <c>mNumFrames</c>. At the clip's own speed (<c>mAnimSpeed</c> 0x10000 with
    ///     <c>TimeScale</c> 256, as the select screen and the traffic play it) each frame is shown for one 30 Hz game
    ///     tick, so a clip of N frames lasts N ticks; a faster move skips whole frames. <c>Decomp_GetAnimTransform</c>
    ///     indexes 0x2A records by <c>mFrame</c> and rebuilds 0x2C matrices when it changes, and
    ///     <c>M3dUtils_InterpolateVectors</c> expands tween keys from the same whole frame (THPS2 prototype OB.cpp,
    ///     DECOMP.cpp, M3DUTILS.cpp, PLAYERSELECT.cpp).
    /// </summary>
    WholeFrames,

    /// <summary>
    ///     Linear in-betweens over N - 1 intervals, for the ports, whose playback was not read, so the PlayStation rule
    ///     is not assumed for them: the N64 writer passes it, and the model parser chooses it for every file the
    ///     PlayStation engine is not known to play (<c>PsxClipFrames.ForRequest</c>): files the N-Gage port plays,
    ///     files on a Dreamcast, Xbox or Windows port's disc or install, and files with no executable in reach.
    /// </summary>
    Interpolated
}
