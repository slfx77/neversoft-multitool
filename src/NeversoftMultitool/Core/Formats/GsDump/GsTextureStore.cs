// SPDX-License-Identifier: 0BSD
// Authored in November 2026 for the replacement of NMT's GS dump interpreter. Written from prose descriptions
// of the earlier interpreter's observable behaviour; the earlier source was not open to the author.

using System.Globalization;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene.ZoneTex;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Resolves TEX0 values into decoded textures, caches them and hands new ones to the texture dump sink.
/// </summary>
internal sealed class GsTextureStore
{
    /// <summary>PSMT8H: 8-bit indices kept in the top byte of 32-bit words.</summary>
    internal const uint PsmT8H = 0x1B;

    /// <summary>The largest texture width or height accepted, in texels.</summary>
    private const int MaxTextureDimension = 4096;

    /// <summary>The 32-bit FNV-1a starting value.</summary>
    private const uint FnvOffsetBasis = 2166136261;

    /// <summary>The 32-bit FNV-1a multiplier.</summary>
    private const uint FnvPrime = 16777619;

    /// <summary>The replay state.</summary>
    private readonly GsReplayState _state;

    /// <summary>The audit records.</summary>
    private readonly GsReplayAudit _audit;

    /// <summary>Creates the texture store over the replay state, with the collaborators it calls.</summary>
    internal GsTextureStore(GsReplayState state, GsReplayAudit audit)
    {
        _state = state;
        _audit = audit;
    }

    /// <summary>
    ///     Turns a TEX0 value into a decoded texture with alpha in GS units, or null when there is none. Results,
    ///     failures included, are cached under the TEX0 value, the TEXA value when the texture's alpha depends on it
    ///     and the look-up table snapshot's number when the texture uses that snapshot.
    /// </summary>
    internal GsTexture? ResolveTexture(ulong tex0)
    {
        if (tex0 == 0)
        {
            return null;
        }

        var fields = new GsTex0(tex0);
        var width = fields.Width;
        var height = fields.Height;
        var psm = fields.Psm;
        var cpsm = fields.Cpsm;
        var texaSensitive = IsTexaSensitive(psm, cpsm);
        var useSnapshot = (psm == Ps2GsVram.PSMT8 || psm == PsmT8H)
                          && _state.Regs.ClutSnapshot is not null
                          && _state.Regs.ClutSnapshotCpsm == cpsm;
        var texaPart = texaSensitive ? _state.Regs.Texa : 0UL;
        var key = new GsTextureKey(tex0, texaPart, useSnapshot ? _state.Regs.ClutGeneration : 0u);

        if (_state.Textures.TryGetValue(key, out var cached))
        {
            if (cached is not null)
            {
                _state.Render.TextureCacheHits++;
            }

            return cached;
        }

        if (width < 1 || width > MaxTextureDimension || height < 1 || height > MaxTextureDimension)
        {
            _audit.Unsupported("texture_dimensions_out_of_range");
            _state.Textures[key] = null;
            return null;
        }

        GsTexture? texture = null;
        string? sourceLabel = null;
        uint? sourceChecksum = null;

        if (IsDecodableTexturePsm(psm))
        {
            if (psm == Ps2GsVram.PSMZ32)
            {
                // Kept from the earlier interpreter: a 32-bit depth buffer sampled as a texture is read as colour.
                _audit.Approximation("texture_psmz32_as_color");
            }

            var composed = _state.Targets.TryComposeSample(fields.Tbp, fields.Tbw, width, height, psm);
            if (composed is not null)
            {
                texture = new GsTexture(width, height, composed);
                sourceLabel = "rt_cache";
                _audit.Approximation("texture_from_rt_cache");
            }
            else
            {
                var decoded = ThawZoneTexVramSupport.DecodeFromTex0(
                    _state.Vram,
                    tex0,
                    flipVertical: false,
                    fixAllZeroAlpha: false,
                    texa: texaSensitive ? _state.Regs.Texa : null,
                    cookedClut: useSnapshot ? _state.Regs.ClutSnapshot : null,
                    rawGsAlpha: true);
                if (decoded is not null && HasNonZeroByte(decoded))
                {
                    texture = new GsTexture(width, height, decoded);
                    if (AllAlphaZero(decoded))
                    {
                        // Kept from the earlier interpreter: colour with zero alpha is kept as it is, because
                        // substituting other colours for it showed wrong-coloured patches.
                        sourceLabel = "vram_all_alpha_zero";
                        _audit.Approximation("texture_vram_all_alpha_zero");
                    }
                    else
                    {
                        sourceLabel = "vram";
                    }
                }
            }
        }
        else
        {
            _audit.Unsupported(string.Create(CultureInfo.InvariantCulture, $"texture_psm_0x{psm:X2}"));
        }

        if (texture is null && _state.Options.TextureResolver is { } resolver)
        {
            var resolved = resolver(tex0);
            if (resolved is not null)
            {
                texture = new GsTexture(resolved.Width, resolved.Height, resolved.Rgba);
                sourceLabel = "external";
                sourceChecksum = resolved.Checksum;
            }
        }

        if (texture is not null && sourceLabel is not null)
        {
            DumpTexture(tex0, texaPart, _state.Regs.Context.Clamp, texture, sourceLabel, sourceChecksum);
        }

        _state.Textures[key] = texture;
        return texture;
    }

    /// <summary>
    ///     True when a texture's alpha depends on TEXA: the 16-bit colour and depth formats, and the indexed
    ///     formats whose look-up table entries are PSMCT16 (TEXA.TA0, TA1 and AEM give 16-bit colours their alpha).
    /// </summary>
    private static bool IsTexaSensitive(uint psm, uint cpsm)
    {
        if (psm is Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S or Ps2GsVram.PSMZ16 or Ps2GsVram.PSMZ16S)
        {
            return true;
        }

        return psm is Ps2GsVram.PSMT8 or Ps2GsVram.PSMT4 && cpsm == Ps2GsVram.PSMCT16;
    }

    /// <summary>True for the texture formats this replay decodes from a render target or from local memory.</summary>
    private static bool IsDecodableTexturePsm(uint psm)
    {
        return psm is Ps2GsVram.PSMCT32
            or Ps2GsVram.PSMCT24
            or Ps2GsVram.PSMCT16
            or Ps2GsVram.PSMCT16S
            or Ps2GsVram.PSMT8
            or Ps2GsVram.PSMT4
            or Ps2GsVram.PSMZ32
            or Ps2GsVram.PSMZ24
            or Ps2GsVram.PSMZ16
            or Ps2GsVram.PSMZ16S;
    }

    /// <summary>True when any byte of the plane is not zero.</summary>
    private static bool HasNonZeroByte(byte[] rgba)
    {
        return rgba.AsSpan().IndexOfAnyExcept((byte)0) >= 0;
    }

    /// <summary>True when every fourth byte (the alpha of each pixel) of the plane is zero.</summary>
    private static bool AllAlphaZero(byte[] rgba)
    {
        for (var alpha = 3; alpha < rgba.Length; alpha += 4)
        {
            if (rgba[alpha] != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    ///     Hands a newly resolved texture to the texture dump sink once for each distinct dump key, cropped to the
    ///     CLAMP region and with a preview alpha, and records the dump in the render audit.
    /// </summary>
    private void DumpTexture(ulong tex0, ulong texa, ulong clamp, GsTexture texture, string sourceLabel,
        uint? sourceChecksum)
    {
        var sink = _state.Options.TextureDumpSink;
        if (sink is null)
        {
            return;
        }

        var fields = new GsTex0(tex0);
        var (regionX, regionY, regionWidth, regionHeight) = DumpRegion(clamp, texture.Width, texture.Height);
        var plane = CropTexture(texture, regionX, regionY, regionWidth, regionHeight);

        // TEX0.TCC = 0 means the texture's alpha is not used, so the dump shows every texel opaque.
        if (fields.Tcc == 0)
        {
            plane = (byte[])plane.Clone();
            for (var alpha = 3; alpha < plane.Length; alpha += 4)
            {
                plane[alpha] = 255;
            }
        }

        var source = sourceLabel;
        string? sourceKey = null;
        if (sourceLabel.StartsWith("vram", StringComparison.Ordinal))
        {
            ClassifyTextureSource(fields, ref source, ref sourceKey);
        }

        var hash = Fnv1a(plane);
        var regionText = string.Create(
            CultureInfo.InvariantCulture,
            $"{regionX:D},{regionY:D},{regionWidth:D}x{regionHeight:D}");
        var dumpKey = string.Create(
            CultureInfo.InvariantCulture,
            $"{tex0:X16}|{texa:X16}|{source}|{sourceKey ?? string.Empty}|{regionText}|{hash:X8}");
        if (!_state.DumpedTextures.Add(dumpKey))
        {
            return;
        }

        var row = new GsTextureDumpAuditRow
        {
            Key = dumpKey,
            Source = source,
            SourceKey = sourceKey,
            Tex0 = string.Create(CultureInfo.InvariantCulture, $"0x{tex0:X16}"),
            Texa = string.Create(CultureInfo.InvariantCulture, $"0x{texa:X16}"),
            ContentHash = hash,
            SourceChecksum = sourceChecksum,
            Tbp = fields.Tbp,
            Tbw = fields.Tbw,
            Psm = fields.Psm,
            Tcc = fields.Tcc,
            Tfx = fields.Tfx,
            Cbp = fields.Cbp,
            Cpsm = fields.Cpsm,
            Csm = fields.Csm,
            Csa = fields.Csa,
            Cld = fields.Cld,
            TextureWidth = texture.Width,
            TextureHeight = texture.Height,
            RegionX = regionX,
            RegionY = regionY,
            Width = regionWidth,
            Height = regionHeight,
            AllAlphaZero = AllAlphaZero(plane)
        };
        row.Path = sink(new GsRuntimeTextureDump(row, plane));
        _state.Render.TextureDumps.Add(row);
    }

    /// <summary>
    ///     The part of a texture a dump shows: the whole texture, narrowed on each axis whose CLAMP wrap mode
    ///     (WMS, WMT) is 2, region clamp, to MINU..MAXU or MINV..MAXV, with reversed ends swapped and every end
    ///     limited to the texture.
    /// </summary>
    private static (int X, int Y, int Width, int Height) DumpRegion(ulong clampValue, int width, int height)
    {
        var clamp = new GsClamp(clampValue);
        var x0 = 0;
        var x1 = width - 1;
        var y0 = 0;
        var y1 = height - 1;
        if (clamp.Wms == 2)
        {
            x0 = (int)clamp.MinU;
            x1 = (int)clamp.MaxU;
        }

        if (clamp.Wmt == 2)
        {
            y0 = (int)clamp.MinV;
            y1 = (int)clamp.MaxV;
        }

        if (x1 < x0)
        {
            (x0, x1) = (x1, x0);
        }

        if (y1 < y0)
        {
            (y0, y1) = (y1, y0);
        }

        x0 = Math.Clamp(x0, 0, width - 1);
        x1 = Math.Clamp(x1, 0, width - 1);
        y0 = Math.Clamp(y0, 0, height - 1);
        y1 = Math.Clamp(y1, 0, height - 1);
        return (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }

    /// <summary>
    ///     The texels of a region, row by row. The texture's own plane is returned without copying when the region
    ///     is the whole texture.
    /// </summary>
    private static byte[] CropTexture(GsTexture texture, int x, int y, int width, int height)
    {
        var rgba = texture.Rgba;
        if (x == 0 && y == 0 && width == texture.Width && rgba.Length == width * height * 4)
        {
            return rgba;
        }

        var cropped = new byte[width * height * 4];
        var rowBytes = width * 4;
        for (var row = 0; row < height; row++)
        {
            var from = ((y + row) * texture.Width + x) * 4;
            var count = Math.Min(rowBytes, rgba.Length - from);
            if (count > 0)
            {
                Array.Copy(rgba, from, cropped, row * rowBytes, count);
            }
        }

        return cropped;
    }

    /// <summary>
    ///     Names what most likely wrote a texture decoded from local memory: the frame buffer at the same base and
    ///     width with the most pixels written, else the image transfer to the same base and width with the most
    ///     bytes. Only storage layouts of the same class count. When neither exists, nothing changes.
    /// </summary>
    private void ClassifyTextureSource(GsTex0 fields, ref string source, ref string? sourceKey)
    {
        var tbp = fields.Tbp;
        var tbw = fields.Tbw;
        var psm = fields.Psm;

        GsFramebufferTargetAudit? bestFrame = null;
        foreach (var row in _state.Render.FramebufferTargets.Values)
        {
            if (row.Fbp != tbp || row.Fbw != tbw || !SameStorageClass(row.Psm, psm))
            {
                continue;
            }

            if (bestFrame is null || row.PixelsWritten > bestFrame.PixelsWritten)
            {
                bestFrame = row;
            }
        }

        if (bestFrame is not null)
        {
            source = "framebuffer";
            sourceKey = GsReplayAudit.FrameKey(new GsFrameTarget(bestFrame.Fbp, bestFrame.Fbw, bestFrame.Psm,
                bestFrame.Fbmsk));
            return;
        }

        GsImageTransferTargetAudit? bestUpload = null;
        foreach (var row in _state.Render.ImageTransferTargets.Values)
        {
            if (row.Dbp != tbp || row.Dbw != tbw || !SameStorageClass(row.Dpsm, psm))
            {
                continue;
            }

            if (bestUpload is null || row.Bytes > bestUpload.Bytes)
            {
                bestUpload = row;
            }
        }

        if (bestUpload is not null)
        {
            source = "image_upload";
            var rect = string.Create(
                CultureInfo.InvariantCulture,
                $"{bestUpload.Width:D}x{bestUpload.Height:D}@{bestUpload.Dsax:D},{bestUpload.Dsay:D}");
            sourceKey = string.Create(
                CultureInfo.InvariantCulture,
                $"DBP={bestUpload.Dbp:D},DBW={bestUpload.Dbw:D},PSM=0x{bestUpload.Dpsm:X2},RECT={rect}");
        }
    }

    /// <summary>
    ///     True when two formats share a storage class: 32 for PSMCT32, PSMCT24, PSMZ32 and PSMZ24; 16 for PSMCT16
    ///     and PSMCT16S; 8 for PSMT8; 4 for PSMT4. Any other format has no class and matches nothing.
    /// </summary>
    private static bool SameStorageClass(uint first, uint second)
    {
        var firstClass = StorageClass(first);
        return firstClass != 0 && firstClass == StorageClass(second);
    }

    /// <summary>The storage class of a format as <see cref="SameStorageClass" /> uses it, or 0 for none.</summary>
    private static int StorageClass(uint psm)
    {
        return psm switch
        {
            Ps2GsVram.PSMCT32 or Ps2GsVram.PSMCT24 or Ps2GsVram.PSMZ32 or Ps2GsVram.PSMZ24 => 32,
            Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S => 16,
            Ps2GsVram.PSMT8 => 8,
            Ps2GsVram.PSMT4 => 4,
            _ => 0
        };
    }

    /// <summary>The 32-bit FNV-1a hash of the bytes.</summary>
    private static uint Fnv1a(ReadOnlySpan<byte> bytes)
    {
        var hash = FnvOffsetBasis;
        foreach (var value in bytes)
        {
            hash ^= value;
            hash = unchecked(hash * FnvPrime);
        }

        return hash;
    }
}
