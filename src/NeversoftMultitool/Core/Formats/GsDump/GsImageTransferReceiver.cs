// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Globalization;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Collects IMAGE-mode data for host-to-local transfers and writes each completed rectangle to local memory.
/// </summary>
internal sealed class GsImageTransferReceiver
{
    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>The audit records.</summary>
    private readonly GsReplayAudit _audit;

    /// <summary>Creates the image transfer receiver over the replay state, with the collaborators it calls.</summary>
    internal GsImageTransferReceiver(GsReplayState state, GsReplayAudit audit)
    {
        _state = state;
        _audit = audit;
    }

    /// <summary>
    ///     Takes the body of one IMAGE-mode GIF tag as data for the host-to-local transfer that BITBLTBUF, TRXPOS
    ///     and TRXREG describe. The data accumulates over as many tags as needed; when the transfer's whole byte
    ///     count has arrived the rectangle is written to local memory, recorded, and the texture cache is cleared.
    /// </summary>
    internal void AppendImageData(ReadOnlySpan<byte> data)
    {
        // TRXDIR.XDIR: 0 is host to local; the other directions are not replayed.
        var direction = GsBits.Field(_state.Regs.TrxDir, 0, 2);
        if (direction != 0)
        {
            _audit.Unsupported(string.Create(CultureInfo.InvariantCulture, $"image_transfer_xdir_{direction:D}"));
            return;
        }

        var shape = CurrentTransferShape();
        if (shape is null)
        {
            return;
        }

        if (_state.Transfer is null || _state.Transfer.Shape != shape.Value)
        {
            if (_state.Transfer is { Received: > 0 } dropped)
            {
                _audit.Unsupported(string.Create(
                    CultureInfo.InvariantCulture,
                    $"image_transfer_interrupted_{dropped.Received:D}_of_{dropped.Shape.ExpectedBytes:D}"));
            }

            _state.Transfer = new GsImageTransfer(shape.Value);
            _state.Render.ImageTransfersStarted++;
        }

        var transfer = _state.Transfer;
        var remaining = transfer.Shape.ExpectedBytes - transfer.Received;
        var copied = Math.Min(remaining, data.Length);
        data[..copied].CopyTo(transfer.Buffer.AsSpan(transfer.Received));
        transfer.Received += copied;
        _state.Render.ImageTransferBytes += copied;
        if (data.Length > remaining)
        {
            _audit.Unsupported("image_transfer_extra_data_ignored");
        }

        if (transfer.Received < transfer.Shape.ExpectedBytes)
        {
            return;
        }

        var done = transfer.Shape;
        _state.Vram.WriteRect(done.Dbp, done.Dbw, done.Dpsm, done.Width, done.Height, transfer.Buffer, done.Dsax,
            done.Dsay);
        _audit.CountImageTransfer(done);
        _state.Render.ImageTransfersCompleted++;
        _state.Transfer = null;
        _state.Textures.Clear();
    }

    /// <summary>
    ///     The transfer the registers describe now: BITBLTBUF's DBP (bits 32-45), DBW (bits 48-53) and DPSM (bits
    ///     56-61), TRXREG's RRW (bits 0-11) and RRH (bits 32-43), TRXPOS's DSAX (bits 32-42) and DSAY (bits
    ///     48-58), and the byte count expected for that format and size. Null, with the reason noted, when the
    ///     rectangle or the byte count is empty.
    /// </summary>
    private GsImageTransferShape? CurrentTransferShape()
    {
        var bitBltBuf = _state.Regs.BitBltBuf;
        var dbp = GsBits.Field(bitBltBuf, 32, 14);
        var dbw = GsBits.Field(bitBltBuf, 48, 6);
        var dpsm = GsBits.Field(bitBltBuf, 56, 6);
        var width = (int)GsBits.Field(_state.Regs.TrxReg, 0, 12);
        var height = (int)GsBits.Field(_state.Regs.TrxReg, 32, 12);
        var dsax = (int)GsBits.Field(_state.Regs.TrxPos, 32, 11);
        var dsay = (int)GsBits.Field(_state.Regs.TrxPos, 48, 11);
        if (width == 0 || height == 0)
        {
            _audit.Unsupported("image_transfer_missing_trxreg");
            return null;
        }

        // Kept from the earlier interpreter: PSMCT24 and every format other than the 16-bit colour and indexed
        // ones are expected at four bytes a pixel.
        var expected = ThawZoneTexVramSupport.GetTransferSizeBytes(dpsm, width, height);
        if (expected <= 0)
        {
            _audit.Unsupported("image_transfer_empty");
            return null;
        }

        return new GsImageTransferShape(dbp, dbw, dpsm, width, height, dsax, dsay, expected);
    }
}
