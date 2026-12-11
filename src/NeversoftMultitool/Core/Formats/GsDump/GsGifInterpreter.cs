// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Buffers.Binary;
using System.Globalization;
using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Replays a PlayStation 2 GS dump in software: it decodes the captured GIF stream, draws into a model of the
///     GS's local memory and reports pictures and audit records for NMT's tests and validation tools.
/// </summary>
/// <remarks>
///     One instance replays one dump. Everything a replay owns is in a <see cref="GsReplayState" />; this class
///     is the replay loop and its results, and it builds the collaborators that share the state: the audit
///     records (<see cref="GsReplayAudit" />), the GIF packets (<see cref="GsGifPacketReader" />), the register
///     writes (<see cref="GsRegisterWriter" />), the primitives (<see cref="GsPrimitiveAssembler" />), the
///     rasterizer (<see cref="GsRasterizer" />), the pixel pipeline (<see cref="GsPixelPipeline" />), the
///     textures (<see cref="GsTextureStore" />), the image transfers (<see cref="GsImageTransferReceiver" />)
///     and the display (<see cref="GsDisplayOutput" />).
/// </remarks>
internal sealed class GsGifInterpreter
{
    /// <summary>The shortest frozen state block whose drawing registers can be read.</summary>
    private const int MinimumStateLength = 425;

    /// <summary>The first state version whose frozen block holds the drawing registers and local memory.</summary>
    private const int MinimumStateVersion = 9;

    /// <summary>The byte offset of drawing context 1 in the frozen state block.</summary>
    private const int StateContextBase = 124;

    /// <summary>The bytes between the two drawing contexts in the frozen state block.</summary>
    private const int StateContextStride = 96;

    /// <summary>How many of the busiest drawn targets are considered for framebuffer snapshots.</summary>
    private const int SnapshotTargetLimit = 8;

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>The audit records.</summary>
    private readonly GsReplayAudit _audit;

    /// <summary>The register writes.</summary>
    private readonly GsRegisterWriter _registers;

    /// <summary>The frame buffer reads and the display.</summary>
    private readonly GsDisplayOutput _display;

    /// <summary>The GIF packet parser.</summary>
    private readonly GsGifPacketReader _packets;

    /// <summary>Creates the interpreter over the replay state, with the collaborators it calls.</summary>
    internal GsGifInterpreter(
        GsReplayState state,
        GsReplayAudit audit,
        GsRegisterWriter registers,
        GsDisplayOutput display,
        GsGifPacketReader packets)
    {
        _state = state;
        _audit = audit;
        _registers = registers;
        _display = display;
        _packets = packets;
    }

    /// <summary>
    ///     Replays a whole dump and returns its pictures and audits: the replay, the final ordering of the audit
    ///     collections and the framebuffer snapshots, in that order.
    /// </summary>
    public static GsGifInterpretation Interpret(GsDumpFile dump, GsGifInterpretOptions options)
    {
        var state = new GsReplayState(options);
        var audit = new GsReplayAudit(state);
        var display = new GsDisplayOutput(state, audit);
        var textureStore = new GsTextureStore(state, audit);
        var pixels = new GsPixelPipeline(state, audit);
        var rasterizer = new GsRasterizer(state, audit, pixels, textureStore, display);
        var primitives = new GsPrimitiveAssembler(state, audit, rasterizer);
        var registers = new GsRegisterWriter(state);
        var transfers = new GsImageTransferReceiver(state, audit);
        var packets = new GsGifPacketReader(state, audit, registers, primitives, transfers);
        var interpreter = new GsGifInterpreter(state, audit, registers, display, packets);
        interpreter.Replay(dump);
        interpreter.OrderAudits();
        var snapshots = interpreter.TakeFramebufferSnapshots();
        foreach (var snapshot in snapshots)
        {
            state.Render.FramebufferSnapshots.Add(new GsFramebufferSnapshotAudit
            {
                Key = snapshot.Key,
                Fbp = snapshot.Fbp,
                Fbw = snapshot.Fbw,
                Psm = snapshot.Psm,
                Fbmsk = snapshot.Fbmsk,
                Width = snapshot.Width,
                Height = snapshot.Height,
                NonBlackPixels = snapshot.NonBlackPixels
            });
        }

        return new GsGifInterpretation
        {
            Gif = state.Gif,
            Render = state.Render,
            DirectPixels = state.DirectPixels ?? state.Output,
            Pixels = state.Output,
            FramebufferSnapshots = snapshots,
            XyzByTex0 = state.XyzByTex0
        };
    }

    /// <summary>
    ///     True for the storage formats a draw target can use here: PSMCT32, PSMCT24, PSMCT16, PSMCT16S and the
    ///     four depth formats PSMZ32, PSMZ24, PSMZ16 and PSMZ16S.
    /// </summary>
    internal static bool IsFramebufferPsmSupported(uint psm)
    {
        return psm is Ps2TexPixelDecoder.PSMCT32
            or Ps2TexPixelDecoder.PSMCT24
            or Ps2TexPixelDecoder.PSMCT16
            or Ps2GsVram.PSMCT16S
            or Ps2GsVram.PSMZ32
            or Ps2GsVram.PSMZ24
            or Ps2GsVram.PSMZ16
            or Ps2GsVram.PSMZ16S;
    }

    /// <summary>
    ///     Loads the initial registers and memory, walks the packets, then takes the direct snapshot, runs the
    ///     optional diagnostic dumps and composes the presented picture.
    /// </summary>
    private void Replay(GsDumpFile dump)
    {
        LoadInitialState(dump);
        ReplayPackets(dump);
        ReportIncompleteTransfer();
        TakeDirectSnapshot();
        DumpVramRegions();
        DumpSurfaces();
        _display.Present(dump);
    }

    /// <summary>
    ///     Reads the registers frozen in the dump's state block and, when present, the initial local memory image.
    ///     A block that is too old or too short loads neither.
    /// </summary>
    private void LoadInitialState(GsDumpFile dump)
    {
        var state = dump.State;
        if (dump.StateVersion < MinimumStateVersion || state.Length < MinimumStateLength)
        {
            _audit.Approximation("initial_gs_state_snapshot_not_decoded");
            return;
        }

        // PRIM is stored as it was frozen, all 64 bits, without the PRIM write's side effects.
        _state.Regs.Prim = ReadState64(state, 4);
        _state.Regs.PrModeCont = ReadState64(state, 12);
        _state.Regs.Texa = ReadState64(state, 36);
        _state.Regs.FogCol = ReadState64(state, 44);
        _state.Regs.Dimx = ReadState64(state, 52);
        _state.Regs.Dthe = ReadState64(state, 60);
        _state.Regs.ColorClamp = GsBits.Flag(ReadState64(state, 68), 0);
        _state.Regs.PixelAlphaBlend = GsBits.Flag(ReadState64(state, 76), 0);
        _state.Regs.BitBltBuf = ReadState64(state, 84);
        _state.Regs.TrxDir = ReadState64(state, 92);
        _state.Regs.TrxPos = ReadState64(state, 100);
        _state.Regs.TrxReg = ReadState64(state, 108);
        for (var index = 0; index < _state.Regs.Contexts.Length; index++)
        {
            var context = _state.Regs.Contexts[index];
            var contextBase = StateContextBase + StateContextStride * index;
            context.XyOffset = ReadState64(state, contextBase);
            context.Tex0 = ReadState64(state, contextBase + 8);
            context.Tex1 = ReadState64(state, contextBase + 16);
            context.Clamp = ReadState64(state, contextBase + 24);
            context.Scissor = ReadState64(state, contextBase + 48);
            context.Alpha = ReadState64(state, contextBase + 56);
            context.Test = ReadState64(state, contextBase + 64);
            context.Fba = ReadState64(state, contextBase + 72);
            context.Frame = ReadState64(state, contextBase + 80);
            context.Zbuf = ReadState64(state, contextBase + 88);
        }

        _registers.WriteRgbaq(ReadState64(state, 316));
        _registers.WriteSt(ReadState64(state, 324));
        _registers.WriteUv(ReadState32(state, 332));

        if (!dump.TryGetInitialGsMemory(out var memory))
        {
            _audit.Approximation("initial_gs_local_memory_not_decoded");
            return;
        }

        _state.Vram.WriteRawBytes(0, memory);
        _state.Render.InitialGsMemorySeeded = true;
        _state.Textures.Clear();

        // The look-up tables are loaded only now because the registers were read before memory existed.
        _registers.LoadClut(_state.Regs.Contexts[0].Tex0);
        _registers.LoadClut(_state.Regs.Contexts[1].Tex0);
    }

    /// <summary>A little-endian 64-bit value of the state block, or 0 when it would run past the end.</summary>
    private static ulong ReadState64(byte[] state, int offset)
    {
        if (offset < 0 || offset > state.Length - 8)
        {
            return 0;
        }

        return BinaryPrimitives.ReadUInt64LittleEndian(state.AsSpan(offset, 8));
    }

    /// <summary>A little-endian 32-bit value of the state block, or 0 when it would run past the end.</summary>
    private static ulong ReadState32(byte[] state, int offset)
    {
        if (offset < 0 || offset > state.Length - 4)
        {
            return 0;
        }

        return BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(offset, 4));
    }

    /// <summary>
    ///     Visits the packets in order: vertical syncs are counted (and may end the replay), PATH1 transfers are
    ///     parsed as GIF packets, other transfers are counted as skipped, and the remaining kinds are ignored.
    /// </summary>
    private void ReplayPackets(GsDumpFile dump)
    {
        var vsyncCount = 0;
        foreach (var packet in dump.Packets)
        {
            switch (packet.Kind)
            {
                case GsDumpPacketKind.VSync:
                    vsyncCount++;
                    _state.Vsync = vsyncCount;
                    if (_state.Options.MaxVsync is { } maxVsync && vsyncCount >= maxVsync)
                    {
                        return;
                    }

                    break;
                case GsDumpPacketKind.Transfer:
                    if (packet.Path is GsTransferPath.Path1Old or GsTransferPath.Path1New)
                    {
                        _packets.ParseGifPackets(packet.Data);
                        _state.Gif.ProcessedVu1Packets++;
                    }
                    else
                    {
                        // Kept from the earlier interpreter: only VU1-fed PATH1 geometry is replayed.
                        _state.Gif.SkippedTransferPackets++;
                    }

                    break;
            }
        }
    }

    /// <summary>
    ///     Notes a host-to-local transfer that received some but not all of its data when the packets ran out;
    ///     that data is never written to memory.
    /// </summary>
    private void ReportIncompleteTransfer()
    {
        if (_state.Transfer is null || _state.Transfer.Received <= 0)
        {
            return;
        }

        _audit.Unsupported(string.Create(
            CultureInfo.InvariantCulture,
            $"image_transfer_incomplete_{_state.Transfer.Received}_of_{_state.Transfer.Shape.ExpectedBytes}"));
    }

    /// <summary>
    ///     Takes the direct snapshot: the render target with the most pixels written (the earliest on a tie),
    ///     copied into the top-left of an opaque black picture. Kept from the earlier interpreter, where it
    ///     replaced a screen-space composite as an approximation of the primary frame buffer before display
    ///     composition.
    /// </summary>
    private void TakeDirectSnapshot()
    {
        var snapshot = GsReplayState.NewOpaqueBlackPicture(_state.Width, _state.Height);
        _state.DirectPixels = snapshot;

        GsFramebufferTargetAudit? busiest = null;
        foreach (var row in _state.Render.FramebufferTargets.Values)
        {
            if (row.PixelsWritten > 0 && (busiest is null || row.PixelsWritten > busiest.PixelsWritten))
            {
                busiest = row;
            }
        }

        if (busiest is null ||
            !_state.Targets.TryGetSurface(busiest.Fbp, busiest.Fbw, busiest.Psm, out var rgba, out var width,
                out var height))
        {
            return;
        }

        var copyWidth = Math.Min(width, _state.Width);
        var copyHeight = Math.Min(height, _state.Height);
        for (var y = 0; y < copyHeight; y++)
        {
            Array.Copy(rgba, y * width * 4, snapshot, y * _state.Width * 4, copyWidth * 4);
        }
    }

    /// <summary>
    ///     Hands each requested local-memory region to the region sink, read with the stored alpha kept so it can
    ///     be compared with raw texture dumps; regions in a format that cannot be read are noted and skipped.
    /// </summary>
    private void DumpVramRegions()
    {
        var regions = _state.Options.DumpVramRegions;
        var sink = _state.Options.DumpVramRegionSink;
        if (regions is null || sink is null)
        {
            return;
        }

        foreach (var region in regions)
        {
            var rgba = _display.ReadFrameRaw(region.Tbp, region.Fbw, region.Psm, region.Width, region.Height);
            if (rgba is null)
            {
                _audit.Approximation($"dump_vram_region_unsupported_psm_0x{region.Psm:X2}");
                continue;
            }

            sink(region.Tbp, region.Fbw, region.Psm, region.Width, region.Height, rgba);
        }
    }

    /// <summary>
    ///     Hands every render-target surface to the surface sink. Kept from the earlier interpreter: this runs
    ///     before the display composition, although the option's documentation says after.
    /// </summary>
    private void DumpSurfaces()
    {
        var sink = _state.Options.DumpFbpBufferSink;
        if (sink is null)
        {
            return;
        }

        foreach (var surface in _state.Targets.Surfaces)
        {
            sink(surface.Fbp, surface.Fbw, surface.Psm, surface.Width, surface.Height, surface.Rgba);
        }
    }

    /// <summary>
    ///     Reads the presented frame buffer and the busiest drawn ones from local memory, once per frame buffer
    ///     key, skipping formats that cannot be read and buffers of width 0.
    /// </summary>
    private List<GsFramebufferSnapshot> TakeFramebufferSnapshots()
    {
        var candidates = new List<GsFrameTarget>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (_state.Render.PresentedFramebuffer)
        {
            AddSnapshotCandidate(
                new GsFrameTarget(
                    _state.Render.PresentedFramebufferFbp,
                    _state.Render.PresentedFramebufferFbw,
                    _state.Render.PresentedFramebufferPsm,
                    0),
                candidates,
                seen);
        }

        foreach (var row in _state.Render.FramebufferTargets.Values.Take(SnapshotTargetLimit))
        {
            AddSnapshotCandidate(new GsFrameTarget(row.Fbp, row.Fbw, row.Psm, row.Fbmsk), candidates, seen);
        }

        var snapshots = new List<GsFramebufferSnapshot>();
        foreach (var target in candidates)
        {
            var key = GsReplayAudit.FrameKey(target);
            var width = ClampSize((int)(target.Fbw * 64), _state.Width);
            var height = _state.Height;
            if (_state.Render.FramebufferTargets.TryGetValue(key, out var row) && row.WriteBounds is { } bounds)
            {
                height = ClampSize(bounds.Y + bounds.Height, _state.Height);
            }

            if (target.Fbp == _state.Render.PresentedFramebufferFbp &&
                target.Fbw == _state.Render.PresentedFramebufferFbw &&
                target.Psm == _state.Render.PresentedFramebufferPsm)
            {
                width = ClampSize(_state.Render.PresentedFramebufferWidth, _state.Width);
                height = ClampSize(_state.Render.PresentedFramebufferHeight, _state.Height);
            }

            var rgba = _display.ReadFrame(target.Fbp, target.Fbw, target.Psm, width, height);
            if (rgba is null)
            {
                continue;
            }

            snapshots.Add(new GsFramebufferSnapshot(
                key,
                target.Fbp,
                target.Fbw,
                target.Psm,
                target.Fbmsk,
                width,
                height,
                GsDisplayOutput.CountNonBlack(rgba),
                rgba));
        }

        return snapshots;
    }

    /// <summary>
    ///     Adds a snapshot candidate unless its key was already added, its format cannot be read or its width
    ///     is 0.
    /// </summary>
    private static void AddSnapshotCandidate(GsFrameTarget target, List<GsFrameTarget> candidates,
        HashSet<string> seen)
    {
        if (!IsFramebufferPsmSupported(target.Psm) || target.Fbw == 0)
        {
            return;
        }

        if (seen.Add(GsReplayAudit.FrameKey(target)))
        {
            candidates.Add(target);
        }
    }

    /// <summary>Limits a snapshot dimension to 1 through the output's dimension.</summary>
    private static int ClampSize(int value, int max)
    {
        return Math.Max(1, Math.Min(value, max));
    }

    /// <summary>
    ///     Puts the audit collections into their reported order and size: counters by count then key, frame
    ///     buffer and transfer rows by volume, the 32 most frequent missing-texture and alpha-failure rows, every
    ///     material, and the TEX0 summary.
    /// </summary>
    private void OrderAudits()
    {
        _state.Gif.RegisterWrites = OrderCounts(_state.Gif.RegisterWrites);
        _state.Gif.XyzWritesByPrimitive = OrderCounts(_state.Gif.XyzWritesByPrimitive);
        _state.Gif.UniqueTex0Count = _state.Tex0Writes.Count;
        _state.Gif.TopTex0ByXyz = _state.XyzByTex0
            .OrderByDescending(entry => entry.Value)
            .Take(64)
            .Select(entry => Tex0Row(entry.Key, entry.Value))
            .ToList();

        foreach (var row in _state.Render.FramebufferTargets.Values)
        {
            row.Tex0Pixels = OrderCounts(row.Tex0Pixels, 16);
        }

        _state.Render.FramebufferTargets = _state.Render.FramebufferTargets
            .OrderByDescending(entry => entry.Value.PixelsWritten)
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(entry => entry.Key, entry => entry.Value);
        _state.Render.ImageTransferTargets = _state.Render.ImageTransferTargets
            .OrderByDescending(entry => entry.Value.Bytes)
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .ToDictionary(entry => entry.Key, entry => entry.Value);
        _state.Render.MissingTextureDraws = _state.MissingTextures.Values
            .OrderByDescending(tally => tally.Draws)
            .ThenBy(tally => tally.Tex0)
            .Take(32)
            .Select(tally => tally.ToRow())
            .ToList();
        _state.Render.AlphaFailureDraws = _state.AlphaFailures.Values
            .OrderByDescending(tally => tally.Pixels)
            .ThenBy(tally => tally.Tex0)
            .Take(32)
            .Select(tally => tally.ToRow())
            .ToList();
        _state.Render.Materials = _state.Materials.Values
            .OrderByDescending(tally => tally.PixelsWritten)
            .ThenByDescending(tally => tally.Draws)
            .ThenBy(tally => tally.Key, StringComparer.Ordinal)
            .Select(tally => tally.ToRow())
            .ToList();
    }

    /// <summary>
    ///     A copy of a counting map ordered by count, largest first, then by key in ordinal order; optionally
    ///     only its first <paramref name="limit" /> entries.
    /// </summary>
    private static Dictionary<string, long> OrderCounts(Dictionary<string, long> counts, int limit = int.MaxValue)
    {
        return counts
            .OrderByDescending(entry => entry.Value)
            .ThenBy(entry => entry.Key, StringComparer.Ordinal)
            .Take(limit)
            .ToDictionary(entry => entry.Key, entry => entry.Value);
    }

    /// <summary>The TEX0 summary row of a value and the vertices written while it was current.</summary>
    private static GsTex0AuditRow Tex0Row(ulong tex0, long xyzWrites)
    {
        var fields = new GsTex0(tex0);
        return new GsTex0AuditRow
        {
            Tex0 = GsReplayAudit.Hex16(tex0),
            Tbp = fields.Tbp,
            Tbw = fields.Tbw,
            Psm = fields.Psm,
            Width = fields.Width,
            Height = fields.Height,
            Cbp = fields.Cbp,
            Cpsm = fields.Cpsm,
            XyzWrites = xyzWrites
        };
    }
}
