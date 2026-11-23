// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>The pixels of one TEX0 value that failed the alpha test one way, in one frame buffer target.</summary>
internal sealed class GsAlphaFailureTally(ulong tex0, string framebufferKey, string failMode)
{
    /// <summary>The TEX0 value current when the pixels failed.</summary>
    public ulong Tex0 { get; } = tex0;

    /// <summary>The failed pixels counted.</summary>
    public long Pixels { get; set; }

    /// <summary>The union of the failed pixels, tallying 1 per pixel.</summary>
    public GsPixelBounds? Bounds { get; set; }

    /// <summary>The audit row with TEX0 decoded.</summary>
    public GsAlphaFailureAuditRow ToRow()
    {
        var fields = new GsTex0(Tex0);
        return new GsAlphaFailureAuditRow
        {
            Tex0 = GsReplayAudit.Hex16(Tex0),
            Tbp = fields.Tbp,
            Tbw = fields.Tbw,
            Psm = fields.Psm,
            Width = fields.Width,
            Height = fields.Height,
            Cbp = fields.Cbp,
            Cpsm = fields.Cpsm,
            FramebufferKey = framebufferKey,
            FailMode = failMode,
            Pixels = Pixels,
            Bounds = Bounds
        };
    }
}
