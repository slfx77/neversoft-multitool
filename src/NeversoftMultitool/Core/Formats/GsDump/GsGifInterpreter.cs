using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.GsDump;

internal sealed partial class GsGifInterpreter
{
    private const int RegisterAd = 0x0E;

    private static readonly Dictionary<int, string> PackedRegisterNames = new()
    {
        [0x00] = "PRIM",
        [0x01] = "RGBAQ",
        [0x02] = "ST",
        [0x03] = "UV",
        [0x04] = "XYZF2",
        [0x05] = "XYZ2",
        [0x06] = "TEX0_1",
        [0x07] = "TEX0_2",
        [0x08] = "CLAMP_1",
        [0x09] = "CLAMP_2",
        [0x0A] = "FOG",
        [0x0C] = "XYZF3",
        [0x0D] = "XYZ3",
        [0x0E] = "A+D",
        [0x0F] = "NOP"
    };

    private static readonly Dictionary<int, string> AdRegisterNames = new()
    {
        [0x00] = "PRIM",
        [0x01] = "RGBAQ",
        [0x02] = "ST",
        [0x03] = "UV",
        [0x04] = "XYZF2",
        [0x05] = "XYZ2",
        [0x06] = "TEX0_1",
        [0x07] = "TEX0_2",
        [0x08] = "CLAMP_1",
        [0x09] = "CLAMP_2",
        [0x0A] = "FOG",
        [0x0C] = "XYZF3",
        [0x0D] = "XYZ3",
        [0x14] = "TEX1_1",
        [0x15] = "TEX1_2",
        [0x16] = "TEX2_1",
        [0x17] = "TEX2_2",
        [0x18] = "XYOFFSET_1",
        [0x19] = "XYOFFSET_2",
        [0x1A] = "PRMODECONT",
        [0x1B] = "PRMODE",
        [0x1C] = "TEXCLUT",
        [0x22] = "SCANMSK",
        [0x34] = "MIPTBP1_1",
        [0x35] = "MIPTBP1_2",
        [0x36] = "MIPTBP2_1",
        [0x37] = "MIPTBP2_2",
        [0x3B] = "TEXA",
        [0x3D] = "FOGCOL",
        [0x3F] = "TEXFLUSH",
        [0x40] = "SCISSOR_1",
        [0x41] = "SCISSOR_2",
        [0x42] = "ALPHA_1",
        [0x43] = "ALPHA_2",
        [0x44] = "DIMX",
        [0x45] = "DTHE",
        [0x46] = "COLCLAMP",
        [0x47] = "TEST_1",
        [0x48] = "TEST_2",
        [0x49] = "PABE",
        [0x4A] = "FBA_1",
        [0x4B] = "FBA_2",
        [0x4C] = "FRAME_1",
        [0x4D] = "FRAME_2",
        [0x4E] = "ZBUF_1",
        [0x4F] = "ZBUF_2",
        [0x50] = "BITBLTBUF",
        [0x51] = "TRXPOS",
        [0x52] = "TRXREG",
        [0x53] = "TRXDIR",
        [0x54] = "HWREG",
        [0x60] = "SIGNAL",
        [0x61] = "FINISH",
        [0x62] = "LABEL"
    };

    private static readonly string[] PrimitiveNames =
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

    private readonly Dictionary<string, AlphaFailureAccumulator> _alphaFailureDraws = [];
    private readonly Dictionary<ulong, float[]> _depthBuffers = [];
    private readonly HashSet<string> _dumpedTextureKeys = [];
    private readonly GsGifAudit _gifAudit = new();
    private readonly Dictionary<string, GsMaterialAccumulator> _materialDraws = [];
    private readonly Dictionary<string, MissingTextureDrawAccumulator> _missingTextureDraws = [];

    private readonly GsGifInterpretOptions _options;
    private readonly byte[] _pixels;
    private readonly GsRenderAudit _renderAudit = new();
    private readonly GsRenderTargetCache _renderTargetCache = new();
    private readonly GsState _state = new();
    private readonly Dictionary<ulong, long> _tex0Writes = [];
    private readonly Dictionary<GsTextureCacheKey, GsTexture?> _textureCache = [];
    private readonly Ps2GsVram _vram = new();

    private readonly Dictionary<ulong, long> _xyzByTex0 = [];

    // Tracks the prior (Fbp << 32) | (Fbw << 16) | Psm captured by MaybeSaveDrawRt when
    // options.SaveRtOnStateTransition is set. ulong.MaxValue is a sentinel "no prior key"
    // so the first qualifying draw always emits an RT.
    private ulong _lastSaveRtTransitionKey = ulong.MaxValue;
    private GsImageTransfer? _activeImageTransfer;
    private int _currentVsync;
    private byte[]? _directPixels;

    /// <summary>
    ///     Monotonic per-draw counter (increments once per rasterized
    ///     primitive draw) giving material state buckets their frame-global
    ///     First/LastDrawIndex ordering facts for the oracle export.
    /// </summary>
    private long _drawSequence;

    private GsGifInterpreter(GsGifInterpretOptions options)
    {
        _options = options;
        _renderAudit.Width = options.Width;
        _renderAudit.Height = options.Height;
        _renderAudit.CoordinateScaleX = options.CoordinateScaleX;
        _renderAudit.CoordinateScaleY = options.CoordinateScaleY;
        _pixels = new byte[options.Width * options.Height * 4];

        for (var i = 0; i < _pixels.Length; i += 4)
        {
            _pixels[i + 3] = 255;
        }
    }

    public static GsGifInterpretation Interpret(GsDumpFile dump, GsGifInterpretOptions options)
    {
        var interpreter = new GsGifInterpreter(options);
        interpreter.Interpret(dump);
        interpreter._gifAudit.RegisterWrites = interpreter._gifAudit.RegisterWrites
            .OrderByDescending(static kv => kv.Value)
            .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
            .ToDictionary(static kv => kv.Key, static kv => kv.Value);
        interpreter._gifAudit.XyzWritesByPrimitive = interpreter._gifAudit.XyzWritesByPrimitive
            .OrderByDescending(static kv => kv.Value)
            .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
            .ToDictionary(static kv => kv.Key, static kv => kv.Value);
        interpreter._gifAudit.TopTex0ByXyz = interpreter._xyzByTex0
            .OrderByDescending(static kv => kv.Value)
            .Take(64)
            .Select(static kv => MakeTex0Row(kv.Key, kv.Value))
            .ToList();
        interpreter._gifAudit.UniqueTex0Count = interpreter._tex0Writes.Count;
        foreach (var row in interpreter._renderAudit.FramebufferTargets.Values)
        {
            row.Tex0Pixels = row.Tex0Pixels
                .OrderByDescending(static kv => kv.Value)
                .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
                .Take(16)
                .ToDictionary(static kv => kv.Key, static kv => kv.Value);
        }

        interpreter._renderAudit.FramebufferTargets = interpreter._renderAudit.FramebufferTargets
            .OrderByDescending(static kv => kv.Value.PixelsWritten)
            .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
            .ToDictionary(static kv => kv.Key, static kv => kv.Value);
        interpreter._renderAudit.ImageTransferTargets = interpreter._renderAudit.ImageTransferTargets
            .OrderByDescending(static kv => kv.Value.Bytes)
            .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
            .ToDictionary(static kv => kv.Key, static kv => kv.Value);
        interpreter._renderAudit.MissingTextureDraws = interpreter._missingTextureDraws.Values
            .OrderByDescending(static row => row.Draws)
            .ThenBy(static row => row.Tex0)
            .Take(32)
            .Select(static row => row.ToAuditRow())
            .ToList();
        interpreter._renderAudit.AlphaFailureDraws = interpreter._alphaFailureDraws.Values
            .OrderByDescending(static row => row.Pixels)
            .ThenBy(static row => row.Tex0)
            .Take(32)
            .Select(static row => row.ToAuditRow())
            .ToList();
        interpreter._renderAudit.Materials = interpreter._materialDraws.Values
            .OrderByDescending(static row => row.PixelsWritten)
            .ThenByDescending(static row => row.Draws)
            .ThenBy(static row => row.Key, StringComparer.Ordinal)
            .Select(static row => row.ToAuditRow())
            .ToList();
        var framebufferSnapshots = interpreter.BuildFramebufferSnapshots();
        interpreter._renderAudit.FramebufferSnapshots = framebufferSnapshots
            .Select(static row => new GsFramebufferSnapshotAudit
            {
                Key = row.Key,
                Fbp = row.Fbp,
                Fbw = row.Fbw,
                Psm = row.Psm,
                Fbmsk = row.Fbmsk,
                Width = row.Width,
                Height = row.Height,
                NonBlackPixels = row.NonBlackPixels
            })
            .ToList();
        return new GsGifInterpretation
        {
            Gif = interpreter._gifAudit,
            Render = interpreter._renderAudit,
            DirectPixels = interpreter._directPixels ?? interpreter._pixels,
            Pixels = interpreter._pixels,
            FramebufferSnapshots = framebufferSnapshots,
            XyzByTex0 = interpreter._xyzByTex0
        };
    }

    private void Interpret(GsDumpFile dump)
    {
        LoadInitialState(dump);
        var vsyncCount = 0;
        foreach (var packet in dump.Packets)
        {
            if (packet.Kind == GsDumpPacketKind.VSync)
            {
                vsyncCount++;
                _currentVsync = vsyncCount;
                if (_options.MaxVsync.HasValue && vsyncCount >= _options.MaxVsync.Value)
                {
                    break;
                }

                continue;
            }

            if (packet.Kind != GsDumpPacketKind.Transfer)
            {
                continue;
            }

            if (packet.Path is GsTransferPath.Path1Old or GsTransferPath.Path1New)
            {
                ParseGifPackets(packet.Data);
                _gifAudit.ProcessedVu1Packets++;
            }
            else
            {
                _gifAudit.SkippedTransferPackets++;
            }
        }

        if (_activeImageTransfer is { BytesWritten: > 0 } transfer)
        {
            NoteUnsupported($"image_transfer_incomplete_{transfer.BytesWritten}_of_{transfer.ExpectedBytes}");
        }

        _directPixels = SnapshotPrimaryFbpBuffer();
        DumpVramRegionsToSink();
        DumpFbpBuffersToSink();
        PresentFromDisplayBuffer(dump);
    }

    private void DumpFbpBuffersToSink()
    {
        if (_options.DumpFbpBufferSink == null)
        {
            return;
        }

        foreach (var (fbp, fbw, psm, width, height, rgba) in _renderTargetCache.Surfaces)
        {
            _options.DumpFbpBufferSink(fbp, fbw, psm, width, height, rgba);
        }
    }

    /// <summary>
    ///     Pre-PCRTC snapshot for diagnostic comparison. Previously this was
    ///     <c>pixels.ToArray()</c> — a screen-space last-write-wins composite across all
    ///     FBPs. After the per-FBP-buffer refactor that pixels[] is empty until PCRTC
    ///     composition runs, so directPixels must be sourced from the per-FBP buffer
    ///     with the most pixel writes (typically the main scene FBP=0). The
    ///     <c>DirectPixelDiff</c> in the audit then measures "primary FBP vs PCSX2
    ///     screenshot" — close enough to the prior semantics for diff-driven debugging,
    ///     and unambiguously per-FBP.
    /// </summary>
    private byte[] SnapshotPrimaryFbpBuffer()
    {
        var output = new byte[_options.Width * _options.Height * 4];
        for (var i = 3; i < output.Length; i += 4)
        {
            output[i] = 255;
        }

        var primaryRow = _renderAudit.FramebufferTargets.Values
            .Where(static row => row.PixelsWritten > 0)
            .OrderByDescending(static row => row.PixelsWritten)
            .FirstOrDefault();
        if (primaryRow == null)
        {
            return output;
        }

        if (!_renderTargetCache.TryGetSurface(primaryRow.Fbp, primaryRow.Fbw, primaryRow.Psm,
                out var rgba, out var width, out var height))
        {
            return output;
        }

        var copyW = Math.Min(width, _options.Width);
        var copyH = Math.Min(height, _options.Height);
        for (var y = 0; y < copyH; y++)
        {
            var src = y * width * 4;
            var dst = y * _options.Width * 4;
            Array.Copy(rgba, src, output, dst, copyW * 4);
        }

        return output;
    }

    private void DumpVramRegionsToSink()
    {
        if (_options.DumpVramRegions == null || _options.DumpVramRegionSink == null)
        {
            return;
        }

        foreach (var (tbp, fbw, psm, w, h) in _options.DumpVramRegions)
        {
            // ReadFramebufferRgbaRaw preserves real alpha for diagnostic comparison against
            // PCSX2's itexraw_XXX_alpha.png companions. PSMZ24/PSMCT24 lose alpha (no native
            // alpha bits), but RGB matches PCSX2's view of the same VRAM region.
            var rgba = ReadFramebufferRgbaRaw(tbp, fbw, psm, w, h);
            if (rgba == null)
            {
                NoteApproximation($"dump_vram_region_unsupported_psm_0x{psm:X2}");
                continue;
            }

            _options.DumpVramRegionSink(tbp, fbw, psm, w, h, rgba);
        }
    }

    private void LoadInitialState(GsDumpFile dump)
    {
        if (dump.StateVersion < 9 || dump.State.Length < 425)
        {
            NoteApproximation("initial_gs_state_snapshot_not_decoded");
            return;
        }

        var data = dump.State.AsSpan();

        static ulong U64(ReadOnlySpan<byte> source, int offset)
        {
            return offset >= 0 && offset + 8 <= source.Length
                ? BinaryPrimitives.ReadUInt64LittleEndian(source[offset..])
                : 0;
        }

        static uint U32(ReadOnlySpan<byte> source, int offset)
        {
            return offset >= 0 && offset + 4 <= source.Length
                ? BinaryPrimitives.ReadUInt32LittleEndian(source[offset..])
                : 0;
        }

        _state.Prim = U64(data, 4);
        _state.PrModeCont = U64(data, 12);
        _state.Texa = U64(data, 36);
        _state.FogColor = U64(data, 44);
        _state.Dthe = U64(data, 60);
        _state.Bitbltbuf = U64(data, 84);
        _state.Trxdir = U64(data, 92);
        _state.Trxpos = U64(data, 100);
        _state.Trxreg = U64(data, 108);

        for (var i = 0; i < 2; i++)
        {
            var context = _state.Contexts[i];
            var offset = 124 + i * 96;
            context.XyOffset = U64(data, offset);
            context.Tex0 = U64(data, offset + 8);
            context.Tex1 = U64(data, offset + 16);
            context.Clamp = U64(data, offset + 24);
            context.Scissor = U64(data, offset + 48);
            context.Alpha = U64(data, offset + 56);
            context.Test = U64(data, offset + 64);
            context.Fba = U64(data, offset + 72);
            context.Frame = U64(data, offset + 80);
            context.Zbuf = U64(data, offset + 88);
        }

        SetRgbaq(U64(data, 316));
        SetSt(U64(data, 324));
        SetUv(U32(data, 332));

        if (dump.TryGetInitialGsMemory(out var memory))
        {
            _vram.WriteRawBytes(0, memory);
            _renderAudit.InitialGsMemorySeeded = true;
            _textureCache.Clear();
            // Seed the on-chip CLUT buffer from the initial TEX0s now that the initial
            // VRAM snapshot is in place (the register parse above ran before VRAM).
            LoadClutForTex0(_state.Contexts[0].Tex0);
            LoadClutForTex0(_state.Contexts[1].Tex0);
        }
        else
        {
            NoteApproximation("initial_gs_local_memory_not_decoded");
        }
    }

    private void ParseGifPackets(ReadOnlySpan<byte> data)
    {
        var offset = 0;
        while (offset + 16 <= data.Length)
        {
            var tagLo = BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]);
            var tagHi = BinaryPrimitives.ReadUInt64LittleEndian(data[(offset + 8)..]);
            var nloop = (int)(tagLo & 0x7FFF);
            var pre = ((tagLo >> 46) & 1) != 0;
            var prim = (tagLo >> 47) & 0x7FF;
            var flg = (int)((tagLo >> 58) & 3);
            var nreg = (int)((tagLo >> 60) & 0xF);
            if (nreg == 0)
            {
                nreg = 16;
            }

            _gifAudit.GifTagCount++;
            if (pre)
            {
                SetPrim(prim);
            }

            offset += 16;
            switch (flg)
            {
                case 0:
                    {
                        var bodyBytes = nloop * nreg * 16;
                        if (offset + bodyBytes > data.Length)
                        {
                            NoteUnsupported("truncated_packed_gif_body");
                            return;
                        }

                        for (var loop = 0; loop < nloop; loop++)
                        {
                            for (var regIndex = 0; regIndex < nreg; regIndex++)
                            {
                                var reg = (int)((tagHi >> (regIndex * 4)) & 0xF);
                                ProcessPackedRegister(reg, data.Slice(offset, 16));
                                offset += 16;
                            }
                        }

                        break;
                    }
                case 1:
                    {
                        var itemCount = nloop * nreg;
                        var bodyBytes = (itemCount * 8 + 15) & ~15;
                        if (offset + bodyBytes > data.Length)
                        {
                            NoteUnsupported("truncated_reglist_gif_body");
                            return;
                        }

                        for (var i = 0; i < itemCount; i++)
                        {
                            var reg = (int)((tagHi >> (i % nreg * 4)) & 0xF);
                            var value = BinaryPrimitives.ReadUInt64LittleEndian(data[(offset + i * 8)..]);
                            ProcessRegisterValue(reg, value, false);
                        }

                        offset += bodyBytes;
                        break;
                    }
                case 2:
                    {
                        var imageBytes = nloop * 16;
                        if (offset + imageBytes > data.Length)
                        {
                            NoteUnsupported("truncated_image_gif_body");
                            return;
                        }

                        WriteImageData(data.Slice(offset, imageBytes));
                        offset += imageBytes;
                        break;
                    }
                case 3:
                    break;
            }
        }
    }

    private void ProcessPackedRegister(int reg, ReadOnlySpan<byte> qword)
    {
        AddRegWrite(PackedRegisterNames.GetValueOrDefault(reg, $"?{reg:X}"));
        if (reg == RegisterAd)
        {
            var value = BinaryPrimitives.ReadUInt64LittleEndian(qword);
            var addr = qword[8];
            var name = AdRegisterNames.GetValueOrDefault(addr, $"?AD{addr:02X}");
            AddRegWrite("AD:" + name);
            ProcessAdRegister(addr, value);
            return;
        }

        var lo = BinaryPrimitives.ReadUInt64LittleEndian(qword);
        ProcessRegisterValue(reg, lo, true, qword);
    }

    private void ProcessRegisterValue(int reg, ulong value, bool packed, ReadOnlySpan<byte> qword = default)
    {
        if (!packed)
        {
            AddRegWrite(PackedRegisterNames.GetValueOrDefault(reg, $"?{reg:X}"));
        }

        switch (reg)
        {
            case 0x00:
                SetPrim(value);
                break;
            case 0x01:
                if (packed && qword.Length >= 16)
                {
                    SetPackedRgba(qword);
                }
                else
                {
                    SetRgbaq(value);
                }

                break;
            case 0x02:
                if (packed && qword.Length >= 12)
                {
                    SetSt(qword);
                }
                else
                {
                    SetSt(value);
                }

                break;
            case 0x03:
                if (packed && qword.Length >= 8)
                {
                    SetPackedUv(qword);
                }
                else
                {
                    SetUv(value);
                }

                break;
            case 0x04:
            case 0x05:
                if (packed && qword.Length >= 16)
                {
                    ProcessPackedXyz(qword, reg == 0x04);
                }
                else
                {
                    ProcessXyz(value, reg == 0x04);
                }

                break;
            case 0x0A:
                SetFog(value);
                break;
            case 0x0C:
            case 0x0D:
                // XYZF3 (0x0C) / XYZ3 (0x0D): force-NoKick vertex variants used for HUD font
                // strip-restart between glyphs. The vertex IS added to the strip buffer so it
                // affects winding parity, but the triangle that would include it is suppressed
                // (PCSX2 GIFRegHandlerXYZ3 / GIFPackedRegHandlerXYZ2 with adc=1).
                if (packed && qword.Length >= 16)
                {
                    ProcessPackedXyz(qword, reg == 0x0C, true);
                }
                else
                {
                    ProcessXyz(value, reg == 0x0C, true);
                }

                break;
            case 0x06:
                SetTex0(value, 0);
                break;
            case 0x07:
                SetTex0(value, 1);
                break;
            case 0x08:
                _state.Contexts[0].Clamp = value;
                break;
            case 0x09:
                _state.Contexts[1].Clamp = value;
                break;
        }
    }

    private void ProcessAdRegister(int addr, ulong value)
    {
        switch (addr)
        {
            case 0x00:
                SetPrim(value);
                break;
            case 0x01:
                SetRgbaq(value);
                break;
            case 0x02:
                SetSt(value);
                break;
            case 0x03:
                SetUv(value);
                break;
            case 0x04:
                ProcessXyz(value, true);
                break;
            case 0x05:
                ProcessXyz(value, false);
                break;
            case 0x0A:
                SetFog(value);
                break;
            case 0x0C:
                ProcessXyz(value, true, true);
                break;
            case 0x0D:
                ProcessXyz(value, false, true);
                break;
            case 0x06:
                SetTex0(value, 0);
                break;
            case 0x07:
                SetTex0(value, 1);
                break;
            case 0x08:
                _state.Contexts[0].Clamp = value;
                break;
            case 0x09:
                _state.Contexts[1].Clamp = value;
                break;
            case 0x14:
                _state.Contexts[0].Tex1 = value;
                break;
            case 0x15:
                _state.Contexts[1].Tex1 = value;
                break;
            case 0x16:
                SetTex2(value, 0);
                break;
            case 0x17:
                SetTex2(value, 1);
                break;
            case 0x18:
                _state.Contexts[0].XyOffset = value;
                break;
            case 0x19:
                _state.Contexts[1].XyOffset = value;
                break;
            case 0x1A:
                _state.PrModeCont = value;
                break;
            case 0x1B:
                SetPrMode(value);
                break;
            case 0x3B:
                _state.Texa = value;
                break;
            case 0x3D:
                _state.FogColor = value;
                break;
            case 0x3F:
                _textureCache.Clear();
                break;
            case 0x40:
                _state.Contexts[0].Scissor = value;
                break;
            case 0x41:
                _state.Contexts[1].Scissor = value;
                break;
            case 0x42:
                _state.Contexts[0].Alpha = value;
                break;
            case 0x43:
                _state.Contexts[1].Alpha = value;
                break;
            case 0x44:
                _state.Dimx = value;
                break;
            case 0x45:
                _state.Dthe = value;
                break;
            case 0x47:
                _state.Contexts[0].Test = value;
                break;
            case 0x48:
                _state.Contexts[1].Test = value;
                break;
            case 0x4A:
                _state.Contexts[0].Fba = value;
                if ((value & 1) != 0)
                {
                    NoteUnsupported("framebuffer_alpha_write");
                }

                break;
            case 0x4B:
                _state.Contexts[1].Fba = value;
                if ((value & 1) != 0)
                {
                    NoteUnsupported("framebuffer_alpha_write");
                }

                break;
            case 0x4C:
                _state.Contexts[0].Frame = value;
                break;
            case 0x4D:
                _state.Contexts[1].Frame = value;
                break;
            case 0x4E:
                _state.Contexts[0].Zbuf = value;
                break;
            case 0x4F:
                _state.Contexts[1].Zbuf = value;
                break;
            case 0x50:
                _state.Bitbltbuf = value;
                break;
            case 0x51:
                _state.Trxpos = value;
                break;
            case 0x52:
                _state.Trxreg = value;
                break;
            case 0x53:
                _state.Trxdir = value;
                break;
        }
    }

    private void AddRegWrite(string name)
    {
        AddCount(_gifAudit.RegisterWrites, name);
    }

    private void NoteUnsupported(string name)
    {
        AddCount(_renderAudit.UnsupportedStates, name);
    }

    private void NoteApproximation(string name)
    {
        AddCount(_renderAudit.Approximations, name);
    }

    private static GsFramebufferTarget DecodeFramebufferTarget(GsContext context)
    {
        return new GsFramebufferTarget(
            (uint)(context.Frame & 0x1FF) << 5,
            (uint)((context.Frame >> 16) & 0x3F),
            (uint)((context.Frame >> 24) & 0x3F),
            (uint)(context.Frame >> 32));
    }

    private static bool IsFramebufferPsmSupported(uint psm)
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

    private void RecordFramebufferDraw(GsFramebufferTarget target)
    {
        var row = GetFramebufferTargetRow(target);
        row.Draws++;
    }

    private void RecordFramebufferPixels(
        GsFramebufferTarget target,
        ulong tex0,
        long pixelsWritten,
        int minX,
        int minY,
        int maxX,
        int maxY)
    {
        if (pixelsWritten <= 0)
        {
            return;
        }

        var row = GetFramebufferTargetRow(target);
        row.PixelsWritten += pixelsWritten;
        row.WriteBounds = MergeBounds(row.WriteBounds, minX, minY, maxX, maxY, pixelsWritten);
        AddCount(row.Tex0Pixels, $"0x{tex0:X16}", pixelsWritten);
    }

    private GsFramebufferTargetAudit GetFramebufferTargetRow(GsFramebufferTarget target)
    {
        var key = MakeFramebufferKey(target);
        if (!_renderAudit.FramebufferTargets.TryGetValue(key, out var row))
        {
            row = new GsFramebufferTargetAudit
            {
                Fbp = target.Fbp,
                Fbw = target.Fbw,
                Psm = target.Psm,
                Fbmsk = target.Fbmsk
            };
            _renderAudit.FramebufferTargets[key] = row;
        }

        return row;
    }

    private void RecordMissingTextureDraw(
        ulong tex0,
        GsFramebufferTarget target,
        int minX,
        int minY,
        int maxX,
        int maxY)
    {
        var framebufferKey = MakeFramebufferKey(target);
        var key = $"{tex0:X16}|{framebufferKey}";
        if (!_missingTextureDraws.TryGetValue(key, out var row))
        {
            row = new MissingTextureDrawAccumulator(tex0, framebufferKey);
            _missingTextureDraws[key] = row;
        }

        row.Draws++;
        row.Bounds = MergeBounds(row.Bounds, minX, minY, maxX, maxY, 1);
    }

    private void RecordAlphaFailure(
        ulong tex0,
        GsFramebufferTarget target,
        GsAlphaTestResult failMode,
        int x,
        int y)
    {
        var framebufferKey = MakeFramebufferKey(target);
        var failModeName = AlphaFailModeName(failMode);
        var key = $"{tex0:X16}|{framebufferKey}|{failModeName}";
        if (!_alphaFailureDraws.TryGetValue(key, out var row))
        {
            row = new AlphaFailureAccumulator(tex0, framebufferKey, failModeName);
            _alphaFailureDraws[key] = row;
        }

        row.Pixels++;
        row.Bounds = MergeBounds(row.Bounds, x, y, x, y, 1);
    }

    private GsMaterialAccumulator BeginMaterialDraw(
        string primitiveName,
        GsFramebufferTarget target,
        int minX,
        int minY,
        int maxX,
        int maxY,
        bool missingTexture,
        GsVertex a,
        GsVertex b,
        GsVertex c,
        int vertexCount)
    {
        var context = _state.Context;
        var key = MakeMaterialKey(primitiveName, context, target);
        if (!_materialDraws.TryGetValue(key, out var row))
        {
            row = new GsMaterialAccumulator(
                key,
                primitiveName,
                _state,
                context,
                target,
                DecodeScissor(context));
            _materialDraws[key] = row;
        }

        // Frame-global draw ordering for the oracle: worldzone pass-order
        // adjudication needs to know WHEN a state bucket drew, not just that
        // it drew.
        _drawSequence++;
        if (row.FirstDrawIndex < 0)
        {
            row.FirstDrawIndex = _drawSequence;
        }

        row.LastDrawIndex = _drawSequence;

        row.Draws++;
        if (missingTexture)
        {
            row.MissingTextureDraws++;
        }

        row.Bounds = MergeBounds(row.Bounds, minX, minY, maxX, maxY, 0);
        row.AddVertex(a);
        if (vertexCount > 1)
        {
            row.AddVertex(b);
        }

        if (vertexCount > 2)
        {
            row.AddVertex(c);
        }

        return row;
    }

    private string MakeMaterialKey(string primitiveName, GsContext context, GsFramebufferTarget target)
    {
        return string.Join(
            '|',
            primitiveName,
            $"PRIM=0x{_state.Prim:X16}",
            $"CTXT={_state.ContextIndex}",
            $"TEX0=0x{context.Tex0:X16}",
            $"TEX1=0x{context.Tex1:X16}",
            $"CLAMP=0x{context.Clamp:X16}",
            $"ALPHA=0x{context.Alpha:X16}",
            $"TEST=0x{context.Test:X16}",
            $"TEXA=0x{_state.Texa:X16}",
            $"FOGCOL=0x{_state.FogColor:X16}",
            $"FRAME={MakeFramebufferKey(target)}",
            $"ZBUF=0x{context.Zbuf:X16}",
            $"SCISSOR=0x{context.Scissor:X16}",
            $"DTHE=0x{_state.Dthe:X16}",
            $"FBA=0x{context.Fba:X16}");
    }

    private void RecordImageTransfer(GsImageTransferDescriptor descriptor)
    {
        var key = MakeImageTransferKey(descriptor);
        if (!_renderAudit.ImageTransferTargets.TryGetValue(key, out var row))
        {
            row = new GsImageTransferTargetAudit
            {
                Dbp = descriptor.Dbp,
                Dbw = descriptor.Dbw,
                Dpsm = descriptor.Dpsm,
                Width = descriptor.Width,
                Height = descriptor.Height,
                Dsax = descriptor.Dsax,
                Dsay = descriptor.Dsay
            };
            _renderAudit.ImageTransferTargets[key] = row;
        }

        row.Transfers++;
        row.Bytes += descriptor.ExpectedBytes;
    }

    private List<GsFramebufferSnapshot> BuildFramebufferSnapshots()
    {
        var targets = new List<GsFramebufferTarget>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void AddTarget(GsFramebufferTarget target)
        {
            if (!IsFramebufferPsmSupported(target.Psm))
            {
                return;
            }

            if (target.Fbw == 0)
            {
                return;
            }

            if (seen.Add(MakeFramebufferKey(target)))
            {
                targets.Add(target);
            }
        }

        if (_renderAudit.PresentedFramebuffer)
        {
            AddTarget(new GsFramebufferTarget(
                _renderAudit.PresentedFramebufferFbp,
                _renderAudit.PresentedFramebufferFbw,
                _renderAudit.PresentedFramebufferPsm,
                0));
        }

        foreach (var row in _renderAudit.FramebufferTargets.Values.Take(8))
        {
            AddTarget(new GsFramebufferTarget(row.Fbp, row.Fbw, row.Psm, row.Fbmsk));
        }

        var snapshots = new List<GsFramebufferSnapshot>(targets.Count);
        foreach (var target in targets)
        {
            var width = Math.Clamp((int)target.Fbw * 64, 1, _options.Width);
            var height = _options.Height;
            if (_renderAudit.FramebufferTargets.TryGetValue(MakeFramebufferKey(target), out var auditRow)
                && auditRow.WriteBounds != null)
            {
                height = Math.Clamp(auditRow.WriteBounds.Y + auditRow.WriteBounds.Height, 1, _options.Height);
            }

            if (target.Fbp == _renderAudit.PresentedFramebufferFbp
                && target.Fbw == _renderAudit.PresentedFramebufferFbw
                && target.Psm == _renderAudit.PresentedFramebufferPsm)
            {
                width = Math.Clamp(_renderAudit.PresentedFramebufferWidth, 1, _options.Width);
                height = Math.Clamp(_renderAudit.PresentedFramebufferHeight, 1, _options.Height);
            }

            var rgba = ReadFramebufferRgba(target.Fbp, target.Fbw, target.Psm, width, height);
            if (rgba == null)
            {
                continue;
            }

            snapshots.Add(new GsFramebufferSnapshot(
                MakeFramebufferKey(target),
                target.Fbp,
                target.Fbw,
                target.Psm,
                target.Fbmsk,
                width,
                height,
                CountNonBlackPixels(rgba),
                rgba));
        }

        return snapshots;
    }

    private static string MakeFramebufferKey(GsFramebufferTarget target)
    {
        return MakeFramebufferKey(target.Fbp, target.Fbw, target.Psm, target.Fbmsk);
    }

    private static string MakeFramebufferKey(uint fbp, uint fbw, uint psm, uint fbmsk)
    {
        return $"FBP={fbp},FBW={fbw},PSM=0x{psm:X2},FBMSK=0x{fbmsk:X8}";
    }

    private static string MakeImageTransferKey(GsImageTransferDescriptor descriptor)
    {
        return
            $"DBP={descriptor.Dbp},DBW={descriptor.Dbw},PSM=0x{descriptor.Dpsm:X2},RECT={descriptor.Width}x{descriptor.Height}@{descriptor.Dsax},{descriptor.Dsay}";
    }

    private static GsPixelBounds MergeBounds(
        GsPixelBounds? current,
        int minX,
        int minY,
        int maxX,
        int maxY,
        long pixels)
    {
        if (current == null)
        {
            return new GsPixelBounds
            {
                X = minX,
                Y = minY,
                Width = maxX - minX + 1,
                Height = maxY - minY + 1,
                NonBlackPixels = pixels
            };
        }

        var x0 = Math.Min(current.X, minX);
        var y0 = Math.Min(current.Y, minY);
        var x1 = Math.Max(current.X + current.Width - 1, maxX);
        var y1 = Math.Max(current.Y + current.Height - 1, maxY);
        return new GsPixelBounds
        {
            X = x0,
            Y = y0,
            Width = x1 - x0 + 1,
            Height = y1 - y0 + 1,
            NonBlackPixels = current.NonBlackPixels + pixels
        };
    }

    private static void AddCount<TKey>(Dictionary<TKey, long> map, TKey key) where TKey : notnull
    {
        map.TryGetValue(key, out var count);
        map[key] = count + 1;
    }

    private static void AddCount<TKey>(Dictionary<TKey, long> map, TKey key, long increment) where TKey : notnull
    {
        map.TryGetValue(key, out var count);
        map[key] = count + increment;
    }

    private static GsTex0AuditRow MakeTex0Row(ulong tex0, long xyzWrites)
    {
        var tw = (int)((tex0 >> 26) & 0xF);
        var th = (int)((tex0 >> 30) & 0xF);
        return new GsTex0AuditRow
        {
            Tex0 = $"0x{tex0:X16}",
            Tbp = (uint)(tex0 & 0x3FFF),
            Tbw = (uint)((tex0 >> 14) & 0x3F),
            Psm = (uint)((tex0 >> 20) & 0x3F),
            Width = 1 << tw,
            Height = 1 << th,
            Cbp = (uint)((tex0 >> 37) & 0x3FFF),
            Cpsm = (uint)((tex0 >> 51) & 0xF),
            XyzWrites = xyzWrites
        };
    }

    private readonly record struct CircuitLayer(byte[]? Rgba, GsPresentedCircuitAudit Audit);

    private sealed class GsMaterialAccumulator(
        string key,
        string primitive,
        GsState state,
        GsContext context,
        GsFramebufferTarget framebuffer,
        (int X0, int Y0, int X1, int Y1) scissor)
    {
        private readonly ulong _alpha = context.Alpha;
        private readonly bool _alphaBlendEnabled = state.Abe;
        private readonly ulong _clamp = context.Clamp;
        private readonly int _contextIndex = state.ContextIndex;
        private readonly ulong _dthe = state.Dthe;
        private readonly ulong _fba = context.Fba;
        private readonly bool _fixedTextureCoordinates = state.Fst;
        private readonly ulong _fogColor = state.FogColor;
        private readonly bool _fogEnabled = state.Fge;
        private readonly GsFramebufferTarget _framebuffer = framebuffer;
        private readonly string _framebufferKey = MakeFramebufferKey(framebuffer);
        private readonly ulong _prim = state.Prim;
        private readonly (int X0, int Y0, int X1, int Y1) _scissor = scissor;
        private readonly ulong _scissorRaw = context.Scissor;
        private readonly ulong _test = context.Test;
        private readonly ulong _tex0 = context.Tex0;
        private readonly ulong _tex1 = context.Tex1;
        private readonly ulong _texa = state.Texa;
        private readonly bool _textureEnabled = state.Tme;
        private readonly ulong _zbuf = context.Zbuf;
        private double _maxA = double.NegativeInfinity;
        private double _maxB = double.NegativeInfinity;
        private double _maxG = double.NegativeInfinity;
        private double _maxQ = double.NegativeInfinity;
        private double _maxR = double.NegativeInfinity;
        private double _maxU = double.NegativeInfinity;
        private double _maxV = double.NegativeInfinity;
        private double _minA = double.PositiveInfinity;
        private double _minB = double.PositiveInfinity;
        private double _minG = double.PositiveInfinity;
        private double _minQ = double.PositiveInfinity;
        private double _minR = double.PositiveInfinity;
        private double _minU = double.PositiveInfinity;
        private double _minV = double.PositiveInfinity;
        private double _sumA;
        private double _sumB;
        private double _sumG;
        private double _sumR;
        private long _vertexCount;

        public string Key { get; } = key;
        private string Primitive { get; } = primitive;
        public long Draws { get; set; }
        public long MissingTextureDraws { get; set; }
        public long PixelsWritten { get; set; }
        public long FirstDrawIndex { get; set; } = -1;
        public long LastDrawIndex { get; set; } = -1;
        public GsPixelBounds? Bounds { get; set; }

        private bool HasVertices => _vertexCount > 0;

        public void AddVertex(GsVertex vertex)
        {
            _vertexCount++;
            _minR = Math.Min(_minR, vertex.R);
            _maxR = Math.Max(_maxR, vertex.R);
            _sumR += vertex.R;
            _minG = Math.Min(_minG, vertex.G);
            _maxG = Math.Max(_maxG, vertex.G);
            _sumG += vertex.G;
            _minB = Math.Min(_minB, vertex.B);
            _maxB = Math.Max(_maxB, vertex.B);
            _sumB += vertex.B;
            _minA = Math.Min(_minA, vertex.A);
            _maxA = Math.Max(_maxA, vertex.A);
            _sumA += vertex.A;
            _minU = Math.Min(_minU, vertex.U);
            _maxU = Math.Max(_maxU, vertex.U);
            _minV = Math.Min(_minV, vertex.V);
            _maxV = Math.Max(_maxV, vertex.V);
            _minQ = Math.Min(_minQ, vertex.Q);
            _maxQ = Math.Max(_maxQ, vertex.Q);
        }

        public GsMaterialAuditRow ToAuditRow()
        {
            var tw = (int)((_tex0 >> 26) & 0xF);
            var th = (int)((_tex0 >> 30) & 0xF);
            var count = Math.Max(1, _vertexCount);
            return new GsMaterialAuditRow
            {
                Key = Key,
                Primitive = Primitive,
                Prim = $"0x{_prim:X16}",
                ContextIndex = _contextIndex,
                TextureEnabled = _textureEnabled,
                FogEnabled = _fogEnabled,
                AlphaBlendEnabled = _alphaBlendEnabled,
                FixedTextureCoordinates = _fixedTextureCoordinates,
                Draws = Draws,
                MissingTextureDraws = MissingTextureDraws,
                PixelsWritten = PixelsWritten,
                FirstDrawIndex = FirstDrawIndex,
                LastDrawIndex = LastDrawIndex,
                Bounds = Bounds,
                MinR = HasVertices ? _minR : 0,
                MaxR = HasVertices ? _maxR : 0,
                AvgR = _sumR / count,
                MinG = HasVertices ? _minG : 0,
                MaxG = HasVertices ? _maxG : 0,
                AvgG = _sumG / count,
                MinB = HasVertices ? _minB : 0,
                MaxB = HasVertices ? _maxB : 0,
                AvgB = _sumB / count,
                MinA = HasVertices ? _minA : 0,
                MaxA = HasVertices ? _maxA : 0,
                AvgA = _sumA / count,
                MinU = HasVertices ? _minU : 0,
                MaxU = HasVertices ? _maxU : 0,
                MinV = HasVertices ? _minV : 0,
                MaxV = HasVertices ? _maxV : 0,
                MinQ = HasVertices ? _minQ : 0,
                MaxQ = HasVertices ? _maxQ : 0,
                Tex0 = $"0x{_tex0:X16}",
                TextureTbp = (uint)(_tex0 & 0x3FFF),
                TextureTbw = (uint)((_tex0 >> 14) & 0x3F),
                TexturePsm = (uint)((_tex0 >> 20) & 0x3F),
                TextureWidth = 1 << tw,
                TextureHeight = 1 << th,
                TextureTcc = (uint)((_tex0 >> 34) & 0x1),
                TextureTfx = (uint)((_tex0 >> 35) & 0x3),
                TextureCbp = (uint)((_tex0 >> 37) & 0x3FFF),
                TextureCpsm = (uint)((_tex0 >> 51) & 0xF),
                TextureCsm = (uint)((_tex0 >> 55) & 0x1),
                TextureCsa = (uint)((_tex0 >> 56) & 0x1F),
                TextureCld = (uint)((_tex0 >> 61) & 0x7),
                Tex1 = $"0x{_tex1:X16}",
                Tex1Lcm = (uint)(_tex1 & 0x1),
                Tex1Mxl = (uint)((_tex1 >> 2) & 0x7),
                Tex1Mmag = (uint)((_tex1 >> 5) & 0x1),
                Tex1Mmin = (uint)((_tex1 >> 6) & 0x7),
                Clamp = $"0x{_clamp:X16}",
                ClampWms = (uint)(_clamp & 0x3),
                ClampWmt = (uint)((_clamp >> 2) & 0x3),
                ClampMinUOrMask = (uint)((_clamp >> 4) & 0x3FF),
                ClampMaxUOrFix = (uint)((_clamp >> 14) & 0x3FF),
                ClampMinVOrMask = (uint)((_clamp >> 24) & 0x3FF),
                ClampMaxVOrFix = (uint)((_clamp >> 34) & 0x3FF),
                Alpha = $"0x{_alpha:X16}",
                AlphaA = (uint)(_alpha & 0x3),
                AlphaB = (uint)((_alpha >> 2) & 0x3),
                AlphaC = (uint)((_alpha >> 4) & 0x3),
                AlphaD = (uint)((_alpha >> 6) & 0x3),
                AlphaFix = (uint)((_alpha >> 32) & 0xFF),
                Test = $"0x{_test:X16}",
                AlphaTestEnabled = (_test & 1) != 0,
                AlphaTestMethod = (uint)((_test >> 1) & 0x7),
                AlphaRef = (uint)((_test >> 4) & 0xFF),
                AlphaFailMode = (uint)((_test >> 12) & 0x3),
                DestinationAlphaTestEnabled = ((_test >> 14) & 1) != 0,
                DestinationAlphaTestMode = (uint)((_test >> 15) & 0x1),
                DepthTestEnabled = ((_test >> 16) & 1) != 0,
                DepthTestMethod = (uint)((_test >> 17) & 0x3),
                Texa = $"0x{_texa:X16}",
                TexaTa0 = (uint)(_texa & 0xFF),
                TexaAem = ((_texa >> 15) & 1) != 0,
                TexaTa1 = (uint)((_texa >> 32) & 0xFF),
                FogColor = $"0x{_fogColor:X16}",
                FramebufferKey = _framebufferKey,
                FramebufferFbp = _framebuffer.Fbp,
                FramebufferFbw = _framebuffer.Fbw,
                FramebufferPsm = _framebuffer.Psm,
                FramebufferMask = _framebuffer.Fbmsk,
                Zbuf = $"0x{_zbuf:X16}",
                Zbp = (uint)(_zbuf & 0x1FF) << 5,
                Zpsm = (uint)((_zbuf >> 24) & 0xF),
                Zmask = ((_zbuf >> 32) & 1) != 0,
                Scissor = $"0x{_scissorRaw:X16}",
                ScissorX0 = _scissor.X0,
                ScissorY0 = _scissor.Y0,
                ScissorX1 = _scissor.X1,
                ScissorY1 = _scissor.Y1,
                DitherEnabled = (_dthe & 1) != 0,
                FramebufferAlphaWriteEnabled = (_fba & 1) != 0
            };
        }
    }

    private sealed class MissingTextureDrawAccumulator(ulong tex0, string framebufferKey)
    {
        public ulong Tex0 { get; } = tex0;
        private string FramebufferKey { get; } = framebufferKey;
        public long Draws { get; set; }
        public GsPixelBounds? Bounds { get; set; }

        public GsMissingTextureDrawAuditRow ToAuditRow()
        {
            var tw = (int)((Tex0 >> 26) & 0xF);
            var th = (int)((Tex0 >> 30) & 0xF);
            return new GsMissingTextureDrawAuditRow
            {
                Tex0 = $"0x{Tex0:X16}",
                Tbp = (uint)(Tex0 & 0x3FFF),
                Tbw = (uint)((Tex0 >> 14) & 0x3F),
                Psm = (uint)((Tex0 >> 20) & 0x3F),
                Width = 1 << tw,
                Height = 1 << th,
                Cbp = (uint)((Tex0 >> 37) & 0x3FFF),
                Cpsm = (uint)((Tex0 >> 51) & 0xF),
                FramebufferKey = FramebufferKey,
                Draws = Draws,
                Bounds = Bounds
            };
        }
    }

    private sealed class AlphaFailureAccumulator(ulong tex0, string framebufferKey, string failMode)
    {
        public ulong Tex0 { get; } = tex0;
        private string FramebufferKey { get; } = framebufferKey;
        private string FailMode { get; } = failMode;
        public long Pixels { get; set; }
        public GsPixelBounds? Bounds { get; set; }

        public GsAlphaFailureAuditRow ToAuditRow()
        {
            var tw = (int)((Tex0 >> 26) & 0xF);
            var th = (int)((Tex0 >> 30) & 0xF);
            return new GsAlphaFailureAuditRow
            {
                Tex0 = $"0x{Tex0:X16}",
                Tbp = (uint)(Tex0 & 0x3FFF),
                Tbw = (uint)((Tex0 >> 14) & 0x3F),
                Psm = (uint)((Tex0 >> 20) & 0x3F),
                Width = 1 << tw,
                Height = 1 << th,
                Cbp = (uint)((Tex0 >> 37) & 0x3FFF),
                Cpsm = (uint)((Tex0 >> 51) & 0xF),
                FramebufferKey = FramebufferKey,
                FailMode = FailMode,
                Pixels = Pixels,
                Bounds = Bounds
            };
        }
    }

    private sealed class GsState
    {
        public ulong Prim { get; set; } = 3;
        public ulong PrModeCont { get; set; } = 1;
        public ulong Texa { get; set; }
        public ulong FogColor { get; set; }
        public ulong Dthe { get; set; }
        public ulong Dimx { get; set; }

        // GS on-chip CLUT buffer model. The GS copies the palette from VRAM into an
        // internal 1KB buffer when TEX0/TEX2 is written with CLD>=1; draws then sample
        // through the on-chip copy, so later VRAM writes to the palette address do NOT
        // affect already-loaded palettes. Games exploit this to time-multiplex a small
        // palette pool (THAW cycles shadow/character LUTs through 0x3590-0x359F). We
        // snapshot the cooked CLUT bytes per load; ClutGeneration keys the texture cache
        // so palette reloads invalidate decoded textures. v1 scope: snapshots serve
        // PSMT8-family reads; PSMT4 slot-accumulation (CSA) keeps the live-VRAM path.
        public byte[]? ClutSnapshot { get; set; }
        public uint ClutSnapshotCpsm { get; set; }
        public uint ClutGeneration { get; set; }
        public uint Cbp0 { get; set; }
        public uint Cbp1 { get; set; }
        public ulong Bitbltbuf { get; set; }
        public ulong Trxpos { get; set; }
        public ulong Trxreg { get; set; }
        public ulong Trxdir { get; set; }
        public GsContext[] Contexts { get; } = [new(), new()];
        public byte ColorR { get; set; } = 128;
        public byte ColorG { get; set; } = 128;
        public byte ColorB { get; set; } = 128;
        public byte ColorA { get; set; } = 128;
        public float S { get; set; }
        public float T { get; set; }
        public float Q { get; set; } = 1f;
        public int U { get; set; }
        public int V { get; set; }
        public byte Fog { get; set; } = 255;
        public List<GsVertex> PrimitiveVertices { get; } = [];
        public int PrimType => (int)(Prim & 0x7);
        public bool Tme => ((Prim >> 4) & 1) != 0;
        public bool Fge => ((Prim >> 5) & 1) != 0;
        public bool Abe => ((Prim >> 6) & 1) != 0;
        public bool Fst => ((Prim >> 8) & 1) != 0;
        public int ContextIndex => (int)((Prim >> 9) & 1);
        public GsContext Context => Contexts[ContextIndex];
    }

    private sealed class GsContext
    {
        public ulong Tex0 { get; set; }
        public ulong Tex1 { get; set; }
        public ulong Clamp { get; set; }
        public ulong Alpha { get; set; } = 0x44;
        public ulong Test { get; set; } = 0x00050000;
        public ulong Frame { get; set; }
        public ulong Zbuf { get; set; }
        public ulong XyOffset { get; set; }
        public ulong Scissor { get; set; }
        public ulong Fba { get; set; }
    }

    private readonly record struct GsVertex(
        float X,
        float Y,
        float Z,
        byte R,
        byte G,
        byte B,
        byte A,
        float U,
        float V,
        float Q,
        byte Fog,
        bool NoKick);

    private sealed record GsTexture(int Width, int Height, byte[] Rgba);

    // The CLUT generation participates in generated equality and prevents stale cached palettes.
    private readonly record struct GsTextureCacheKey(ulong Tex0, ulong Texa,
        [property: JetBrains.Annotations.UsedImplicitly] uint ClutGen);

    private readonly record struct GsSample(float R, float G, float B, float A);

    private enum GsAlphaTestResult
    {
        Pass,
        FailKeep,
        FailFramebufferOnly,
        FailZBufferOnly,
        FailRgbOnly
    }

    private readonly record struct GsFramebufferTarget(uint Fbp, uint Fbw, uint Psm, uint Fbmsk);

    private readonly record struct GsImageTransferDescriptor(
        uint Dbp,
        uint Dbw,
        uint Dpsm,
        int Width,
        int Height,
        int Dsax,
        int Dsay,
        int ExpectedBytes);

    private sealed class GsImageTransfer(GsImageTransferDescriptor descriptor)
    {
        public GsImageTransferDescriptor Descriptor { get; } = descriptor;
        public byte[] Buffer { get; } = new byte[descriptor.ExpectedBytes];
        public int BytesWritten { get; set; }
        public int ExpectedBytes => Descriptor.ExpectedBytes;
    }
}
