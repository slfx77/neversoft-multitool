// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Globalization;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Writes the replay's audit records: frame buffer rows, missing-texture and alpha-failure tallies, material
///     buckets, image transfers and the unsupported and approximated states.
/// </summary>
internal sealed class GsReplayAudit
{
    /// <summary>The audit name of each primitive type, indexed by PRIM bits 0 to 2.</summary>
    internal static readonly string[] PrimitiveNames =
    [
        "POINT",
        "LINE",
        "LINE_STRIP",
        "TRIANGLE",
        "TRIANGLE_STRIP",
        "TRIANGLE_FAN",
        "SPRITE",
        "INVALID"
    ];

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>Creates the audit writer over the replay state.</summary>
    internal GsReplayAudit(GsReplayState state)
    {
        _state = state;
    }

    /// <summary>The frame buffer a context draws into, decoded from its FRAME register.</summary>
    internal GsFrameTarget FrameTarget(GsDrawingContext context)
    {
        return new GsFrame(context.Frame).Target;
    }

    /// <summary>The text key of a frame buffer target, for example "FBP=0,FBW=10,PSM=0x00,FBMSK=0x00000000".</summary>
    internal static string FrameKey(GsFrameTarget target)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"FBP={target.Fbp},FBW={target.Fbw},PSM=0x{target.Psm:X2},FBMSK=0x{target.Fbmsk:X8}");
    }

    /// <summary>The text of a 64-bit register value: "0x" and 16 upper-case hexadecimal digits.</summary>
    internal static string Hex16(ulong value)
    {
        return $"0x{value:X16}";
    }

    /// <summary>The audit row of a frame buffer target, created on first use.</summary>
    private GsFramebufferTargetAudit FrameRow(GsFrameTarget target)
    {
        var key = FrameKey(target);
        if (!_state.Render.FramebufferTargets.TryGetValue(key, out var row))
        {
            row = new GsFramebufferTargetAudit
            {
                Fbp = target.Fbp,
                Fbw = target.Fbw,
                Psm = target.Psm,
                Fbmsk = target.Fbmsk
            };
            _state.Render.FramebufferTargets[key] = row;
        }

        return row;
    }

    /// <summary>Counts one draw into a frame buffer target.</summary>
    internal void CountFrameDraw(GsFrameTarget target)
    {
        FrameRow(target).Draws++;
    }

    /// <summary>
    ///     Adds the pixels a draw wrote to its target's row: the total, the written rectangle and the pixels per
    ///     TEX0 value. Nothing happens when no pixel was written.
    /// </summary>
    internal void CountFramePixels(GsFrameTarget target, ulong tex0, long pixels,
        int minX, int minY, int maxX, int maxY)
    {
        if (pixels <= 0)
        {
            return;
        }

        var row = FrameRow(target);
        row.PixelsWritten += pixels;
        row.WriteBounds = MergeBounds(row.WriteBounds, minX, minY, maxX, maxY, pixels);
        Count(row.Tex0Pixels, Hex16(tex0), pixels);
    }

    /// <summary>Counts a textured draw whose texture could not be found, per TEX0 value and target.</summary>
    internal void CountMissingTexture(ulong tex0, GsFrameTarget target, int minX, int minY, int maxX, int maxY)
    {
        var frameKey = FrameKey(target);
        var key = $"{tex0:X16}|{frameKey}";
        if (!_state.MissingTextures.TryGetValue(key, out var tally))
        {
            tally = new GsMissingTextureTally(tex0, frameKey);
            _state.MissingTextures[key] = tally;
        }

        tally.Draws++;
        tally.Bounds = MergeBounds(tally.Bounds, minX, minY, maxX, maxY, 1);
    }

    /// <summary>Counts one pixel that failed the alpha test, per TEX0 value, target and failure outcome.</summary>
    internal void CountAlphaFailure(ulong tex0, GsFrameTarget target, GsAlphaOutcome outcome, int x, int y)
    {
        var frameKey = FrameKey(target);
        var failMode = GsAlphaTest.OutcomeName(outcome);
        var key = $"{tex0:X16}|{frameKey}|{failMode}";
        if (!_state.AlphaFailures.TryGetValue(key, out var tally))
        {
            tally = new GsAlphaFailureTally(tex0, frameKey, failMode);
            _state.AlphaFailures[key] = tally;
        }

        tally.Pixels++;
        tally.Bounds = MergeBounds(tally.Bounds, x, y, x, y, 1);
    }

    /// <summary>
    ///     Starts a draw in the material bucket of the current drawing state, creating the bucket on first use:
    ///     numbers the draw, counts it, widens the bucket's rectangle and adds the draw's vertices (b when there
    ///     are two or more, c when there are three). The caller adds the pixels written.
    /// </summary>
    internal GsMaterialTally BeginMaterial(string primitive, GsFrameTarget target,
        int minX, int minY, int maxX, int maxY, bool missingTexture,
        in GsVertex a, in GsVertex b, in GsVertex c, int vertexCount)
    {
        var context = _state.Regs.Context;
        var frameKey = FrameKey(target);
        var key = string.Join(
            '|',
            primitive,
            "PRIM=" + Hex16(_state.Regs.Prim),
            "CTXT=" + _state.Regs.ContextIndex.ToString(CultureInfo.InvariantCulture),
            "TEX0=" + Hex16(context.Tex0),
            "TEX1=" + Hex16(context.Tex1),
            "CLAMP=" + Hex16(context.Clamp),
            "ALPHA=" + Hex16(context.Alpha),
            "TEST=" + Hex16(context.Test),
            "TEXA=" + Hex16(_state.Regs.Texa),
            "FOGCOL=" + Hex16(_state.Regs.FogCol),
            "FRAME=" + frameKey,
            "ZBUF=" + Hex16(context.Zbuf),
            "SCISSOR=" + Hex16(context.Scissor),
            "DTHE=" + Hex16(_state.Regs.Dthe),
            "FBA=" + Hex16(context.Fba));
        if (!_state.Materials.TryGetValue(key, out var tally))
        {
            tally = new GsMaterialTally(
                key,
                primitive,
                _state.Regs.Prim,
                _state.Regs.ContextIndex,
                context,
                _state.Regs.Texa,
                _state.Regs.FogCol,
                _state.Regs.Dthe,
                target,
                frameKey,
                _state.ScissorRect(context));
            _state.Materials[key] = tally;
        }

        _state.DrawSequence++;
        if (tally.FirstDrawIndex == -1)
        {
            tally.FirstDrawIndex = _state.DrawSequence;
        }

        tally.LastDrawIndex = _state.DrawSequence;
        tally.Draws++;
        if (missingTexture)
        {
            tally.MissingTextureDraws++;
        }

        tally.Bounds = MergeBounds(tally.Bounds, minX, minY, maxX, maxY, 0);
        tally.AddVertex(a);
        if (vertexCount > 1)
        {
            tally.AddVertex(b);
        }

        if (vertexCount > 2)
        {
            tally.AddVertex(c);
        }

        return tally;
    }

    /// <summary>Counts a completed host-to-local transfer and its bytes, per destination and rectangle.</summary>
    internal void CountImageTransfer(GsImageTransferShape shape)
    {
        var rectangle = string.Create(
            CultureInfo.InvariantCulture,
            $"{shape.Width}x{shape.Height}@{shape.Dsax},{shape.Dsay}");
        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"DBP={shape.Dbp},DBW={shape.Dbw},PSM=0x{shape.Dpsm:X2},RECT={rectangle}");
        if (!_state.Render.ImageTransferTargets.TryGetValue(key, out var row))
        {
            row = new GsImageTransferTargetAudit
            {
                Dbp = shape.Dbp,
                Dbw = shape.Dbw,
                Dpsm = shape.Dpsm,
                Width = shape.Width,
                Height = shape.Height,
                Dsax = shape.Dsax,
                Dsay = shape.Dsay
            };
            _state.Render.ImageTransferTargets[key] = row;
        }

        row.Transfers++;
        row.Bytes += shape.ExpectedBytes;
    }

    /// <summary>Counts a state or feature the replay does not model.</summary>
    internal void Unsupported(string name)
    {
        Count(_state.Render.UnsupportedStates, name);
    }

    /// <summary>Counts a place where the replay only approximates the hardware.</summary>
    internal void Approximation(string name)
    {
        Count(_state.Render.Approximations, name);
    }

    /// <summary>Adds <paramref name="amount" /> to a counting map's entry, starting it at 0.</summary>
    internal static void Count<TKey>(Dictionary<TKey, long> map, TKey key, long amount = 1) where TKey : notnull
    {
        map.TryGetValue(key, out var current);
        map[key] = current + amount;
    }

    /// <summary>
    ///     The union of a rectangle with the inclusive rectangle from (minX, minY) to (maxX, maxY), its tally
    ///     increased by <paramref name="count" />. Without an existing rectangle the new one is returned as is.
    /// </summary>
    private static GsPixelBounds MergeBounds(GsPixelBounds? bounds, int minX, int minY, int maxX, int maxY,
        long count)
    {
        if (bounds is null)
        {
            return new GsPixelBounds
            {
                X = minX,
                Y = minY,
                Width = maxX - minX + 1,
                Height = maxY - minY + 1,
                NonBlackPixels = count
            };
        }

        var left = Math.Min(bounds.X, minX);
        var top = Math.Min(bounds.Y, minY);
        var right = Math.Max(bounds.X + bounds.Width - 1, maxX);
        var bottom = Math.Max(bounds.Y + bounds.Height - 1, maxY);
        return new GsPixelBounds
        {
            X = left,
            Y = top,
            Width = right - left + 1,
            Height = bottom - top + 1,
            NonBlackPixels = bounds.NonBlackPixels + count
        };
    }
}
