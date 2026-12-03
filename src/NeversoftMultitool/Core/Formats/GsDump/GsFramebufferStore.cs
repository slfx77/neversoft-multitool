// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Texture.Ps2;

namespace NeversoftMultitool.Core.Formats.GsDump;

/// <summary>Keeps replayed framebuffer pixels in their original screen-space coordinates.</summary>
internal sealed class GsFramebufferStore
{
    private const int BytesPerPixel = 4;
    private const int PageWidth = 64;
    private const int BlocksPerPage = 32;
    private const int WordPageHeight = 32;
    private const int HalfwordPageHeight = 64;
    private const int BandRows = 16;
    private const uint MaxFbw = 63; // FRAME and DISPFB encode FBW in six bits.

    private const byte Unwritten = 0;
    private const byte UnknownAlpha = 1;
    private const byte ClearAlpha = 2;
    private const byte SetAlpha = 3;

    private static readonly int MaxImagePixels = Array.MaxLength / BytesPerPixel;

    private readonly Dictionary<(uint Fbp, uint Fbw, uint Psm), Surface> _surfaces = [];
    private readonly List<Surface> _registrationOrder = [];

    internal IEnumerable<(uint Fbp, uint Fbw, uint Psm, int Width, int Height, byte[] Rgba)> Surfaces
    {
        get
        {
            foreach (var surface in _registrationOrder)
            {
                if (surface.Height == 0)
                {
                    continue;
                }

                var (fbp, fbw, psm) = surface.Key;
                yield return (fbp, fbw, psm, surface.Width, surface.Height, surface.Snapshot(false));
            }
        }
    }

    internal void WritePixel(uint fbp, uint fbw, uint psm, int x, int y,
        byte r, byte g, byte b, byte a, bool? storedAlphaBit = null)
    {
        if (fbw is 0 or > MaxFbw || x < 0 || y < 0 || !CanStore(psm))
        {
            return;
        }

        var key = (fbp, fbw, psm);
        if (!_surfaces.TryGetValue(key, out var surface))
        {
            surface = new Surface(key);
            _registrationOrder.EnsureCapacity(_registrationOrder.Count + 1);
            _surfaces.Add(key, surface);
            _registrationOrder.Add(surface);
        }

        surface.Write(x, y, r, g, b, a, storedAlphaBit);
    }

    internal bool TryReadScreenSpacePixel(uint fbp, uint fbw, uint psm, int x, int y,
        out (byte R, byte G, byte B, byte A) rgba)
    {
        if (_surfaces.TryGetValue((fbp, fbw, psm), out var surface))
        {
            return surface.TryRead(x, y, out rgba);
        }

        rgba = default;
        return false;
    }

    internal bool TryGetSurface(uint fbp, uint fbw, uint psm, out byte[] rgba, out int width, out int height) =>
        TrySnapshot(fbp, fbw, psm, display: false, out rgba, out width, out height);

    internal bool TryGetDisplaySurface(uint fbp, uint fbw, uint psm, out byte[] rgba, out int width, out int height) =>
        TrySnapshot(fbp, fbw, psm, display: true, out rgba, out width, out height);

    private bool TrySnapshot(uint fbp, uint fbw, uint psm, bool display, out byte[] rgba, out int width, out int height)
    {
        if (_surfaces.TryGetValue((fbp, fbw, psm), out var surface) && surface.Height > 0)
        {
            rgba = surface.Snapshot(display && IsColor16(psm));
            width = surface.Width;
            height = surface.Height;
            return true;
        }

        rgba = [];
        width = 0;
        height = 0;
        return false;
    }

    internal byte[]? TryComposeSample(uint tbp, uint tbw, int tw, int th, uint tpsm)
    {
        if (tw <= 0 || th <= 0 || (long)tw * th > MaxImagePixels)
        {
            return null;
        }

        var wordFormat = IsWordFormat(tpsm);
        if (!wordFormat && !IsColor16(tpsm))
        {
            return null;
        }

        var pageHeight = wordFormat ? WordPageHeight : HalfwordPageHeight;
        var widthInPages = 1u + (uint)(tw - 1) / PageWidth;
        var preferredStride = tbw == 0 ? widthInPages : tbw;
        var sample = Compose(tbp, tbw, tw, th, tpsm, preferredStride, pageHeight);
        return sample ?? (tbw == 0 ? null : Compose(tbp, 0, tw, th, tpsm, widthInPages, pageHeight));
    }

    private byte[]? Compose(uint tbp, uint requiredFbw, int tw, int th, uint tpsm, uint stride, int pageHeight)
    {
        byte[]? sample = null;
        foreach (var surface in _registrationOrder)
        {
            var (fbp, fbw, psm) = surface.Key;
            if (surface.Height == 0 || fbp < tbp || (requiredFbw != 0 && fbw != requiredFbw))
            {
                continue;
            }

            if (psm != tpsm && (pageHeight != WordPageHeight || !IsWordFormat(psm)))
            {
                continue;
            }

            var page = (fbp - tbp) / BlocksPerPage;
            var x = (long)(page % stride) * PageWidth;
            var y = (long)(page / stride) * pageHeight;
            if (x >= tw || y >= th)
            {
                continue;
            }

            surface.Overlay(ref sample, tw, th, (int)x, (int)y);
        }

        return sample;
    }

    private static bool CanStore(uint psm) =>
        IsWordFormat(psm) || IsColor16(psm) || psm is Ps2GsVram.PSMZ16 or Ps2GsVram.PSMZ16S;

    private static bool IsWordFormat(uint psm) =>
        psm is Ps2GsVram.PSMCT32 or Ps2GsVram.PSMCT24 or Ps2GsVram.PSMZ32 or Ps2GsVram.PSMZ24;

    private static bool IsColor16(uint psm) => psm is Ps2GsVram.PSMCT16 or Ps2GsVram.PSMCT16S;

    private sealed class Surface
    {
        private readonly Dictionary<int, RowBand> _bands = [];
        private readonly int _maxHeight;

        public (uint Fbp, uint Fbw, uint Psm) Key { get; }
        public int Width { get; }
        public int Height { get; private set; }

        public Surface((uint Fbp, uint Fbw, uint Psm) key)
        {
            Key = key;
            Width = (int)key.Fbw * PageWidth;
            _maxHeight = MaxImagePixels / Width;
        }

        public void Write(int x, int y, byte r, byte g, byte b, byte a, bool? storedAlphaBit)
        {
            if (x >= Width || y >= _maxHeight)
            {
                return;
            }

            var bandIndex = y / BandRows;
            if (!_bands.TryGetValue(bandIndex, out var band))
            {
                band = new RowBand(Width * BandRows);
                _bands.Add(bandIndex, band);
            }

            var pixel = y % BandRows * Width + x;
            var offset = pixel * BytesPerPixel;
            band.Rgba[offset] = r;
            band.Rgba[offset + 1] = g;
            band.Rgba[offset + 2] = b;
            band.Rgba[offset + 3] = a;
            band.Status[pixel] = storedAlphaBit switch
            {
                true => SetAlpha,
                false => ClearAlpha,
                null => UnknownAlpha
            };
            Height = Math.Max(Height, y + 1);
        }

        public bool TryRead(int x, int y, out (byte R, byte G, byte B, byte A) rgba)
        {
            rgba = default;
            if (x < 0 || x >= Width || y < 0 || y >= Height || !_bands.TryGetValue(y / BandRows, out var band))
            {
                return false;
            }

            var pixel = y % BandRows * Width + x;
            if (band.Status[pixel] == Unwritten)
            {
                return false;
            }

            var offset = pixel * BytesPerPixel;
            rgba = (band.Rgba[offset], band.Rgba[offset + 1], band.Rgba[offset + 2], band.Rgba[offset + 3]);
            return true;
        }

        public byte[] Snapshot(bool expandStoredAlpha)
        {
            var image = new byte[Width * Height * BytesPerPixel];
            foreach (var (bandIndex, band) in _bands)
            {
                var firstRow = bandIndex * BandRows;
                var pixels = Math.Min(BandRows, Height - firstRow) * Width;
                var destination = image.AsSpan(firstRow * Width * BytesPerPixel, pixels * BytesPerPixel);
                band.Rgba.AsSpan(0, destination.Length).CopyTo(destination);
                if (!expandStoredAlpha)
                {
                    continue;
                }

                for (var pixel = 0; pixel < pixels; pixel++)
                {
                    var status = band.Status[pixel];
                    if (status == UnknownAlpha)
                    {
                        throw new InvalidOperationException("A 16-bit framebuffer pixel has no stored alpha bit.");
                    }

                    destination[pixel * BytesPerPixel + 3] = status == SetAlpha ? (byte)128 : (byte)0;
                }
            }

            return image;
        }

        public void Overlay(ref byte[]? image, int width, int height, int x, int y)
        {
            var columns = Math.Min(Width, width - x);
            var rows = Math.Min(Height, height - y);
            foreach (var (bandIndex, band) in _bands)
            {
                var firstRow = bandIndex * BandRows;
                var bandRows = Math.Min(BandRows, rows - firstRow);
                if (bandRows <= 0)
                {
                    continue;
                }

                var destination = (y + firstRow) * width + x;
                if (Width == width && x == 0)
                {
                    // Full-width bands are contiguous in both the source and destination.
                    band.CopyWrittenRuns(0, bandRows * columns, ref image, width * height, destination);
                    continue;
                }

                for (var row = 0; row < bandRows; row++)
                {
                    band.CopyWrittenRuns(row * Width, columns, ref image, width * height, destination + row * width);
                }
            }
        }
    }

    // Row bands grow independently and the status plane distinguishes written black from holes.
    private sealed class RowBand(int pixels)
    {
        public byte[] Rgba { get; } = new byte[pixels * BytesPerPixel];
        public byte[] Status { get; } = new byte[pixels];

        public void CopyWrittenRuns(int source, int count, ref byte[]? image, int imagePixels, int destination)
        {
            var status = Status.AsSpan(source, count);
            var cursor = 0;
            while (cursor < count)
            {
                var skip = status[cursor..].IndexOfAnyExcept(Unwritten);
                if (skip < 0)
                {
                    break;
                }

                cursor += skip;
                var runLength = status[cursor..].IndexOf(Unwritten);
                if (runLength < 0)
                {
                    runLength = count - cursor;
                }

                image ??= new byte[imagePixels * BytesPerPixel];
                Rgba.AsSpan((source + cursor) * BytesPerPixel, runLength * BytesPerPixel)
                    .CopyTo(image.AsSpan((destination + cursor) * BytesPerPixel));
                cursor += runLength;
            }
        }
    }
}
