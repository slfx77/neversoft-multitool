// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>The missing-texture draws of one TEX0 value into one frame buffer target.</summary>
internal sealed class GsMissingTextureTally(ulong tex0, string framebufferKey)
{
    /// <summary>The TEX0 value whose texture was missing.</summary>
    public ulong Tex0 { get; } = tex0;

    /// <summary>The draws counted.</summary>
    public long Draws { get; set; }

    /// <summary>The union of the draws' rectangles, tallying 1 per draw.</summary>
    public GsPixelBounds? Bounds { get; set; }

    /// <summary>The audit row with TEX0 decoded.</summary>
    public GsMissingTextureDrawAuditRow ToRow()
    {
        var fields = new GsTex0(Tex0);
        return new GsMissingTextureDrawAuditRow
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
            Draws = Draws,
            Bounds = Bounds
        };
    }
}
