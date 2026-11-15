using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>
///     Per-(FBP, FBW, PSM) screen-space surface store. Mirrors framebuffer pixel writes
///     into a logical surface keyed by the destination tuple. Three uses:
///     <list type="bullet">
///         <item>
///             Texture samples whose TBP overlaps a surface can be composed from the cache
///             (<see cref="TryComposeSample" />) instead of going through the shared VRAM
///             swizzle path, sidestepping FBW-aliasing artifacts on multi-FBW writes to
///             the same FBP (the THAW bloom-pyramid pattern).
///         </item>
///         <item>
///             <see cref="GsGifInterpreter" /> reads back per-pixel destination colors via
///             <see cref="TryReadScreenSpacePixel" /> when <c>BlendPixel</c>'s VRAM read
///             path isn't available (unsupported PSMs / Fbw=0).
///         </item>
///         <item>
///             PCRTC composition reads circuit framebuffers via
///             <see cref="TryGetDisplaySurface" />. Per-FBP isolation is what keeps the cyan HUD
///             overlay (FBP=11200) separate from the main scene (FBP=0) without
///             last-write-wins stomping (THAW magenta SPECIAL meter artifact).
///         </item>
///     </list>
///     Modeled on PCSX2 HW's per-(FBP, FBW) render-target cache.
/// </summary>
internal sealed class GsRenderTargetCache
{
    private readonly Dictionary<RtKey, RenderTargetSurface> _surfaces = [];

    /// <summary>
    ///     All cached surfaces in insertion order. Used by the diagnostic
    ///     <c>--dump-fbp-buffers</c> CLI option to inspect per-FBP screen-space content
    ///     without going through the VRAM swizzle path.
    /// </summary>
    public IEnumerable<(uint Fbp, uint Fbw, uint Psm, int Width, int Height, byte[] Rgba)> Surfaces
    {
        get
        {
            foreach (var (_, surface) in _surfaces)
            {
                if (surface.MaxYWritten < 0)
                {
                    continue;
                }

                yield return (surface.Fbp, surface.Fbw, surface.Psm, surface.Width,
                    surface.MaxYWritten + 1, surface.SnapshotRgba());
            }
        }
    }

    /// <summary>
    ///     Mirror a framebuffer pixel write to the matching surface. Creates the surface
    ///     on first write. PSMs not page-aligned in the GS register set are skipped.
    /// </summary>
    /// <param name="fbp">Framebuffer base in GS blocks.</param>
    /// <param name="fbw">Framebuffer stride in 64-pixel units.</param>
    /// <param name="psm">Framebuffer storage format.</param>
    /// <param name="x">Surface pixel column.</param>
    /// <param name="y">Surface pixel row.</param>
    /// <param name="r">Post-write red channel.</param>
    /// <param name="g">Post-write green channel.</param>
    /// <param name="b">Post-write blue channel.</param>
    /// <param name="a">Existing TEXA-expanded alpha retained for texture and destination reads.</param>
    /// <param name="storedAlphaBit">Post-mask PSMCT16/16S alpha bit, independent of TEXA; ignored for other formats.
    /// Null preserves texture-only callers but refuses a subsequent display snapshot of that written pixel.</param>
    public void WritePixel(uint fbp, uint fbw, uint psm, int x, int y, byte r, byte g, byte b, byte a,
        bool? storedAlphaBit = null)
    {
        if (fbw == 0 || x < 0 || y < 0)
        {
            return;
        }

        if (!IsSupportedPsm(psm))
        {
            return;
        }

        var key = new RtKey(fbp, fbw, psm);
        if (!_surfaces.TryGetValue(key, out var surface))
        {
            surface = new RenderTargetSurface(fbp, fbw, psm);
            _surfaces[key] = surface;
        }

        surface.Write(x, y, r, g, b, a, storedAlphaBit);
    }

    /// <summary>
    ///     Returns the stored RGBA at (x, y) of the surface keyed by (fbp, fbw, psm),
    ///     or false if no surface exists or the pixel hasn't been written. Used by
    ///     <c>BlendPixel</c>'s VRAM-unavailable fallback path: matches PCSX2 SW renderer's
    ///     behavior of reading Cd from the screen-space target color, not from raw VRAM.
    /// </summary>
    public bool TryReadScreenSpacePixel(uint fbp, uint fbw, uint psm, int x, int y,
        out (byte R, byte G, byte B, byte A) rgba)
    {
        rgba = default;
        if (fbw == 0 || x < 0 || y < 0)
        {
            return false;
        }

        if (!IsSupportedPsm(psm))
        {
            return false;
        }

        var key = new RtKey(fbp, fbw, psm);
        if (!_surfaces.TryGetValue(key, out var surface))
        {
            return false;
        }

        if (x >= surface.Width)
        {
            return false;
        }

        var pixelIdx = y * surface.Width + x;
        if (!surface.IsPixelWritten(pixelIdx))
        {
            return false;
        }

        var byteIdx = pixelIdx * 4;
        rgba = (surface.Rgba[byteIdx], surface.Rgba[byteIdx + 1],
            surface.Rgba[byteIdx + 2], surface.Rgba[byteIdx + 3]);
        return true;
    }

    /// <summary>
    ///     Returns the full per-(FBP, FBW, PSM) surface as a freshly-allocated RGBA8888
    ///     buffer plus its dimensions, preserving the existing texture/readback alpha.
    ///     PCRTC uses <see cref="TryGetDisplaySurface" /> for its independent 16-bit alpha.
    ///     Both retain the exact FBW identity instead of reading shared aliased VRAM.
    ///     Returns false if no populated surface is registered.
    /// </summary>
    public bool TryGetSurface(uint fbp, uint fbw, uint psm,
        out byte[] rgba, out int width, out int height) =>
        TryGetSurface(fbp, fbw, psm, out rgba, out width, out height, forDisplay: false);

    /// <summary>Copies the same isolated surface, using its stored 16-bit alpha as a 0/128 display weight.</summary>
    /// <param name="fbp">Framebuffer base in GS blocks.</param>
    /// <param name="fbw">Exact framebuffer stride in 64-pixel units.</param>
    /// <param name="psm">Exact framebuffer storage format.</param>
    /// <param name="rgba">Detached RGBA snapshot; texture alpha remains unchanged in the cache.</param>
    /// <param name="width">Width of the copied surface, or zero when absent.</param>
    /// <param name="height">Populated surface height, or zero when absent.</param>
    /// <returns>False only when no populated surface exists for this exact key.</returns>
    /// <exception cref="InvalidOperationException">A written 16-bit pixel has no retained stored alpha bit.
    /// This must not become a VRAM fallback, which could read a different FBW's aliased content.</exception>
    public bool TryGetDisplaySurface(uint fbp, uint fbw, uint psm,
        out byte[] rgba, out int width, out int height) =>
        TryGetSurface(fbp, fbw, psm, out rgba, out width, out height, forDisplay: true);

    /// <summary>Looks up one exact surface and copies either its existing texture data or display alpha.</summary>
    /// <param name="fbp">Framebuffer base in GS blocks.</param>
    /// <param name="fbw">Exact framebuffer stride.</param>
    /// <param name="psm">Exact storage format.</param>
    /// <param name="rgba">Detached snapshot, empty when absent.</param>
    /// <param name="width">Copied surface width, zero when absent.</param>
    /// <param name="height">Copied surface height, zero when absent.</param>
    /// <param name="forDisplay">Selects retained 16-bit alpha instead of TEXA-expanded alpha.</param>
    /// <returns>Whether a populated surface exists; missing display metadata throws.</returns>
    private bool TryGetSurface(uint fbp, uint fbw, uint psm,
        out byte[] rgba, out int width, out int height, bool forDisplay)
    {
        rgba = [];
        width = 0;
        height = 0;
        var key = new RtKey(fbp, fbw, psm);
        if (!_surfaces.TryGetValue(key, out var surface))
        {
            return false;
        }

        if (surface.MaxYWritten < 0)
        {
            return false;
        }

        rgba = surface.SnapshotRgba(forDisplay);
        width = surface.Width;
        height = surface.MaxYWritten + 1;
        return true;
    }

    /// <summary>
    ///     Try to compose the sampled region from existing render-target surfaces.
    ///     Returns RGBA8888 bytes of width*height pixels, or null if no surface
    ///     overlaps the sample's address range. The composition walks PSMCT-family
    ///     surfaces whose FBP block-address falls within the sample's range and
    ///     blits each surface's pixels into the matching offset of the output.
    /// </summary>
    public byte[]? TryComposeSample(uint tbp, uint tbw, int tw, int th, uint tpsm)
    {
        if (!IsSupportedPsm(tpsm) || tw <= 0 || th <= 0)
        {
            return null;
        }

        // PSMCT32/24 pages are 64x32 pixels; PSMCT16/16S pages are 64x64.
        // FBW/TBW still counts 64-pixel page columns for both families. Keep the
        // 16 and 16S layouts separate: their page geometry matches, but their
        // within-page block swizzles do not.
        var pageHeight = GetComposePageHeight(tpsm);
        if (pageHeight == 0)
        {
            return null;
        }

        var fallbackPagesPerRow = DivideRoundUp(tw, 64);
        var samplePageRows = DivideRoundUp(th, pageHeight);

        // Two passes, strided-preferred:
        //   1. Only surfaces whose write FBW matches the sample's TBW, placed at the
        //      TBW page stride. When the game re-reads a buffer at the stride it wrote
        //      (the common case), this serves the isolated per-FBW content and keeps
        //      other-stride writes to the same FBP out of the sample. Overlaying BOTH
        //      layouts at offset 0 — the previous behavior — fed misplaced content into
        //      THAW's recursive bloom ping-pong, amplifying a phantom left-decaying haze
        //      over dark scenes (0x2BC0 written at fbw10 and fbw4 simultaneously).
        //   2. If no matched surface contributes any pixel, fall back to the legacy
        //      any-FBW overlay so cross-stride reads (bloom seeding passes re-reading
        //      fbw10 content at tbw4) keep their previous content instead of dropping
        //      to transparent black.
        var matched = ComposePass(tbp, tw, th, tpsm,
            tbw != 0 ? (int)tbw : fallbackPagesPerRow, tbw, samplePageRows, pageHeight);
        if (matched != null)
        {
            return matched;
        }

        return ComposePass(tbp, tw, th, tpsm,
            fallbackPagesPerRow, 0, samplePageRows, pageHeight);
    }

    private byte[]? ComposePass(uint tbp, int tw, int th, uint tpsm,
        int samplePagesPerRow, uint requiredFbw, int samplePageRows, int pageHeight)
    {
        if (samplePagesPerRow <= 0 || samplePageRows <= 0)
        {
            return null;
        }

        // Sample's total page span (one page = 32 blocks). The sample reads VRAM block
        // addresses [tbp, tbp + samplePageRows * samplePagesPerRow * 32).
        var sampleBlocksTotal = (uint)(samplePagesPerRow * samplePageRows * 32);
        var sampleBlockEnd = tbp + sampleBlocksTotal;

        byte[]? output = null;
        var anyHit = false;

        foreach (var (_, surface) in _surfaces)
        {
            if (!CanComposeSurface(tpsm, surface.Psm))
            {
                continue;
            }

            if (requiredFbw != 0 && surface.Fbw != requiredFbw)
            {
                continue;
            }

            var surfacePagesTall = (surface.MaxYWritten + pageHeight) / pageHeight;
            if (surfacePagesTall <= 0)
            {
                continue;
            }

            var surfaceBlockStart = surface.Fbp;

            // Surface starts before the sample, or after the sample's range — skip.
            if (surfaceBlockStart < tbp || surfaceBlockStart >= sampleBlockEnd)
            {
                continue;
            }

            var blockOffset = (int)(surfaceBlockStart - tbp);
            var pageOffset = blockOffset / 32;
            var samplePageRow = pageOffset / samplePagesPerRow;
            var samplePageCol = pageOffset % samplePagesPerRow;
            var sampleX0 = samplePageCol * 64;
            var sampleY0 = samplePageRow * pageHeight;

            // Allocate output lazily so we don't pay for a 4MB buffer if no surface matches.
            output ??= new byte[tw * th * 4];

            var blitW = Math.Min(surface.Width, tw - sampleX0);
            var blitH = Math.Min(surface.MaxYWritten + 1, th - sampleY0);

            for (var y = 0; y < blitH; y++)
            {
                var dstY = sampleY0 + y;
                if (dstY < 0 || dstY >= th)
                {
                    continue;
                }

                for (var x = 0; x < blitW; x++)
                {
                    var srcPixelIdx = y * surface.Width + x;
                    if (!surface.IsPixelWritten(srcPixelIdx))
                    {
                        continue;
                    }

                    var dstX = sampleX0 + x;
                    if (dstX < 0 || dstX >= tw)
                    {
                        continue;
                    }

                    var srcByteIdx = srcPixelIdx * 4;
                    var dstByteIdx = (dstY * tw + dstX) * 4;
                    output[dstByteIdx] = surface.Rgba[srcByteIdx];
                    output[dstByteIdx + 1] = surface.Rgba[srcByteIdx + 1];
                    output[dstByteIdx + 2] = surface.Rgba[srcByteIdx + 2];
                    output[dstByteIdx + 3] = surface.Rgba[srcByteIdx + 3];
                    anyHit = true;
                }
            }
        }

        return anyHit ? output : null;
    }

    /// <summary>
    ///     Every PSM that <see cref="GsGifInterpreter.IsFramebufferPsmSupported" /> accepts
    ///     as a draw target. The surface stores post-write RGBA8888 regardless of source
    ///     PSM — Session 1 of the per-FBP-buffer refactor needs ALL framebuffer-targeting
    ///     PSMs tracked (not just PSMCT32 family) so PCRTC composition and BlendPixel Cd
    ///     reads can route through the per-FBP buffer for any draw target.
    /// </summary>
    private static bool IsSupportedPsm(uint psm)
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

    private static bool IsPsmct32Family(uint psm)
    {
        return psm is Ps2TexPixelDecoder.PSMCT32
            or Ps2TexPixelDecoder.PSMCT24
            or Ps2GsVram.PSMZ32
            or Ps2GsVram.PSMZ24;
    }

    private static int GetComposePageHeight(uint psm)
    {
        if (IsPsmct32Family(psm))
        {
            return 32;
        }

        return psm is Ps2TexPixelDecoder.PSMCT16 or Ps2GsVram.PSMCT16S ? 64 : 0;
    }

    private static bool CanComposeSurface(uint texturePsm, uint surfacePsm)
    {
        if (IsPsmct32Family(texturePsm))
        {
            return IsPsmct32Family(surfacePsm);
        }

        // PSMCT16 and PSMCT16S share 64x64 page geometry but have different block
        // permutations. Cross-layout reinterpretation must keep using GS VRAM.
        return surfacePsm == texturePsm
               && texturePsm is Ps2TexPixelDecoder.PSMCT16 or Ps2GsVram.PSMCT16S;
    }

    private static int DivideRoundUp(int value, int divisor)
    {
        return (value + divisor - 1) / divisor;
    }

    // These fields distinguish render targets through the record's generated equality.
    [JetBrains.Annotations.UsedImplicitly(JetBrains.Annotations.ImplicitUseKindFlags.Access,
        JetBrains.Annotations.ImplicitUseTargetFlags.Members)]
    private readonly record struct RtKey(uint Fbp, uint Fbw, uint Psm);

    private sealed class RenderTargetSurface
    {
        private const int RowChunkHeight = 32;
        private int _allocatedHeight;

        private bool[] _written;
        // Only PSMCT16/16S allocate this plane. Zero means missing metadata;
        // 1 means a known clear bit, 0x81 a known set bit. Unwritten pixels stay zero.
        private byte[]? _storedAlphaBits;

        /// <summary>Allocates one row chunk and an independent stored-alpha plane only for 16-bit display formats.</summary>
        /// <param name="fbp">Framebuffer base used by this isolated surface.</param>
        /// <param name="fbw">Framebuffer width in 64-pixel units.</param>
        /// <param name="psm">Storage format determining whether stored display alpha is needed.</param>
        public RenderTargetSurface(uint fbp, uint fbw, uint psm)
        {
            Fbp = fbp;
            Fbw = fbw;
            Psm = psm;
            Width = (int)(fbw * 64);
            _allocatedHeight = RowChunkHeight;
            Rgba = new byte[Width * _allocatedHeight * 4];
            _written = new bool[Width * _allocatedHeight];
            if (psm is Ps2TexPixelDecoder.PSMCT16 or Ps2GsVram.PSMCT16S)
            {
                _storedAlphaBits = new byte[Width * _allocatedHeight];
            }
        }

        public uint Fbp { get; }
        public uint Fbw { get; }
        public uint Psm { get; }
        public int Width { get; }
        public byte[] Rgba { get; private set; }
        public int MaxYWritten { get; private set; } = -1;

        /// <summary>Stores existing color bytes and, for 16-bit targets only, the independent post-write alpha bit.</summary>
        /// <param name="x">Surface column.</param>
        /// <param name="y">Surface row.</param>
        /// <param name="r">Post-write red.</param>
        /// <param name="g">Post-write green.</param>
        /// <param name="b">Post-write blue.</param>
        /// <param name="a">Existing expanded alpha.</param>
        /// <param name="storedAlphaBit">Known stored bit, or null when unavailable.</param>
        public void Write(int x, int y, byte r, byte g, byte b, byte a, bool? storedAlphaBit)
        {
            if (x < 0 || y < 0 || x >= Width)
            {
                return;
            }

            if (y >= _allocatedHeight)
            {
                Grow(y + 1);
            }

            var pixelIdx = y * Width + x;
            var byteIdx = pixelIdx * 4;
            Rgba[byteIdx] = r;
            Rgba[byteIdx + 1] = g;
            Rgba[byteIdx + 2] = b;
            Rgba[byteIdx + 3] = a;
            if (_storedAlphaBits is not null)
            {
                _storedAlphaBits[pixelIdx] = storedAlphaBit switch
                {
                    true => (byte)0x81,
                    false => (byte)1,
                    null => (byte)0
                };
            }
            _written[pixelIdx] = true;
            if (y > MaxYWritten)
            {
                MaxYWritten = y;
            }
        }

        public bool IsPixelWritten(int pixelIdx)
        {
            return pixelIdx >= 0 && pixelIdx < _written.Length && _written[pixelIdx];
        }

        /// <summary>
        ///     Copy of the RGBA buffer trimmed to (Width, MaxYWritten+1) for external
        ///     consumers (PCRTC composition, diagnostic dumps). Returns a fresh array so
        ///     callers can't mutate the surface storage. The full allocated height may be
        ///     larger than the trim (lazy growth rounds up to RowChunkHeight chunks).
        /// </summary>
        /// <param name="forDisplay">Replaces only 16-bit alpha with its stored 0/128 display weight.</param>
        /// <returns>A detached snapshot; unwritten pixels remain transparent black.</returns>
        /// <exception cref="InvalidOperationException">Display was requested for a written pixel without its stored bit.</exception>
        public byte[] SnapshotRgba(bool forDisplay = false)
        {
            var height = MaxYWritten < 0 ? 0 : MaxYWritten + 1;
            var bytes = Width * height * 4;
            var copy = new byte[bytes];
            Array.Copy(Rgba, copy, bytes);
            if (forDisplay && _storedAlphaBits is not null)
            {
                for (var pixel = 0; pixel < bytes / 4; pixel++)
                {
                    if (!_written[pixel])
                    {
                        continue;
                    }
                    var stored = _storedAlphaBits[pixel];
                    if (stored == 0)
                    {
                        throw new InvalidOperationException("The 16-bit display surface has a written pixel without its stored alpha bit.");
                    }
                    copy[pixel * 4 + 3] = (byte)(stored & 0x80);
                }
            }
            return copy;
        }

        /// <summary>Grows all surface planes together, retaining stored alpha independently of expanded texture alpha.</summary>
        /// <param name="requiredHeight">Minimum pixel height needed by the pending write.</param>
        private void Grow(int requiredHeight)
        {
            var newHeight = (requiredHeight + RowChunkHeight - 1) / RowChunkHeight * RowChunkHeight;
            var newRgba = new byte[Width * newHeight * 4];
            var newWritten = new bool[Width * newHeight];
            Array.Copy(Rgba, newRgba, Rgba.Length);
            Array.Copy(_written, newWritten, _written.Length);
            byte[]? newStoredAlphaBits = null;
            if (_storedAlphaBits is not null)
            {
                newStoredAlphaBits = new byte[Width * newHeight];
                Array.Copy(_storedAlphaBits, newStoredAlphaBits, _storedAlphaBits.Length);
            }
            Rgba = newRgba;
            _storedAlphaBits = newStoredAlphaBits;
            _written = newWritten;
            _allocatedHeight = newHeight;
        }
    }
}
