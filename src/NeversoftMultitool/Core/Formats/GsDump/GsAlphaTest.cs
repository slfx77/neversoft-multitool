// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     The alpha test of TEST: its outcome for one pixel, the write mask of an RGB-only fail and the text an
///     outcome is recorded under. Pure functions; the pixel pipeline and the audit call them.
/// </summary>
internal static class GsAlphaTest
{
    /// <summary>DATE compares the stored alpha bit. With 24-bit targets DATE rejects the entire draw.</summary>
    internal static bool PassesDestination(GsTest test, uint psm, byte alpha) =>
        !test.Date || ((psm & 0xF) != Ps2GsVram.PSMCT24 && (uint)(alpha >> 7) == test.Datm);

    /// <summary>
    ///     TEST.ATE, ATST, AREF and AFAIL on the unfloored source alpha. On a fail, AFAIL 3 (RGB only) becomes 1
    ///     (frame buffer only) when FRAME bits 24 to 27 are not zero, kept from the earlier interpreter, so RGB only
    ///     remains only for PSMCT32 and PSMZ32 targets.
    /// </summary>
    internal static GsAlphaOutcome Outcome(GsTest test, float alpha, uint framePsm)
    {
        if (!test.Ate)
        {
            return GsAlphaOutcome.Pass;
        }

        float reference = test.Aref;
        var passes = test.Atst switch
        {
            0 => false,
            1 => true,
            2 => alpha < reference,
            3 => alpha <= reference,
            4 => MathF.Abs(alpha - reference) < 0.5f,
            5 => alpha >= reference,
            6 => alpha > reference,
            _ => MathF.Abs(alpha - reference) >= 0.5f
        };
        if (passes)
        {
            return GsAlphaOutcome.Pass;
        }

        var failMode = test.Afail;
        if (failMode == 3 && (framePsm & 0xF) != 0)
        {
            failMode = 1;
        }

        return failMode switch
        {
            0 => GsAlphaOutcome.FailKeep,
            1 => GsAlphaOutcome.FailFramebufferOnly,
            2 => GsAlphaOutcome.FailZBufferOnly,
            _ => GsAlphaOutcome.FailRgbOnly
        };
    }

    /// <summary>
    ///     The extra write mask of an RGB-only alpha fail: the stored alpha byte for PSMCT32, the alpha bit for the
    ///     16-bit colour formats (never reached, because those fails become frame-buffer-only) and nothing otherwise.
    /// </summary>
    internal static uint RgbOnlyMask(uint framePsm)
    {
        return framePsm switch
        {
            Ps2TexPixelDecoder.PSMCT32 => 0xFF00_0000u,
            Ps2TexPixelDecoder.PSMCT16 or Ps2GsVram.PSMCT16S => 0x8000u,
            _ => 0u
        };
    }

    /// <summary>
    ///     The text an alpha-test outcome is recorded under: "keep", "fb_only", "zb_only", "rgb_only", or "pass"
    ///     for a pass.
    /// </summary>
    internal static string OutcomeName(GsAlphaOutcome outcome)
    {
        return outcome switch
        {
            GsAlphaOutcome.FailKeep => "keep",
            GsAlphaOutcome.FailFramebufferOnly => "fb_only",
            GsAlphaOutcome.FailZBufferOnly => "zb_only",
            GsAlphaOutcome.FailRgbOnly => "rgb_only",
            _ => "pass"
        };
    }
}
