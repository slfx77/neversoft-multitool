using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Maps;

namespace NeversoftMultitool.Core.Rendering.Level2d;

/// <summary>The original Zodiac park artwork, sampled at native resolution or as a bounded overview.</summary>
internal sealed class ZodiacLevel2DSource : ILevel2DRegionSource
{
    private static readonly IReadOnlyList<Level2DLayer> ArtOnly = Array.AsReadOnly(new[] { Level2DLayer.Art });
    private readonly ZodiacScene.Scene _scene;
    private readonly uint[] _rgba = new uint[256];

    private ZodiacLevel2DSource(string name, ZodiacScene.Scene scene)
    {
        DisplayName = name;
        _scene = scene;
        for (var i = 1; i < _rgba.Length; i++)
        {
            var colour = BinaryPrimitives.ReadUInt16LittleEndian(scene.Data.AsSpan(scene.PaletteOffset + i * 2));
            _rgba[i] = 0xff000000u | Expand(colour) | Expand(colour >> 5) << 8 | Expand(colour >> 10) << 16;
        }
        static uint Expand(int colour)
        {
            var value = (uint)(colour & 31);
            return value << 3 | value >> 2;
        }
    }

    public string DisplayName { get; }
    public int Width => _scene.Width;
    public int Height => _scene.Height;
    public IReadOnlyList<Level2DLayer> Layers => ArtOnly;
    internal MapLayer? RailLayer { get; private init; }

    internal static ZodiacLevel2DSource Load(AssetSource source, CancellationToken token = default,
        bool includeRails = false)
    {
        token.ThrowIfCancellationRequested();
        if (!ZodiacLevelCatalog.IsLevelMember(source.EntryName))
            throw new InvalidDataException("This Zodiac member is not a park.");
        long? declared = source is ArchiveAssetSource original ? original.Entry.Size : null;
        if (declared is <= 0 or > ZodiacLevelCatalog.MaxMemberBytes)
            throw new InvalidDataException("The Zodiac park member is invalid or too large.");
        using var stream = source.OpenRead(token);
        var length = declared ?? (stream.CanSeek ? stream.Length : 0);
        if (length is <= 0 or > ZodiacLevelCatalog.MaxMemberBytes)
            throw new InvalidDataException("The Zodiac park member is invalid or too large.");
        var data = new byte[(int)length];
        for (var offset = 0; offset < data.Length;)
        {
            token.ThrowIfCancellationRequested();
            var read = stream.Read(data.AsSpan(offset, Math.Min(65536, data.Length - offset)));
            if (read == 0) throw new EndOfStreamException("The Zodiac park member was truncated.");
            offset += read;
        }
        if (stream.ReadByte() >= 0) throw new InvalidDataException("The Zodiac park member grew during reading.");
        if (data[0] == ZodiacLvc.Type)
        {
            if (data.Length < ZodiacLvc.HeaderSize ||
                BinaryPrimitives.ReadUInt32LittleEndian(data) >> 8 > ZodiacLevelCatalog.MaxMemberBytes)
                throw new InvalidDataException("The decoded Zodiac park exceeds its size limit.");
            data = ZodiacLvc.Decompress(data, token);
        }
        var scene = ZodiacScene.Parse(data, token);
        return new ZodiacLevel2DSource(ZodiacLevelCatalog.GetDisplayName(source.EntryName), scene)
        {
            RailLayer = includeRails ? ZodiacRailLayer.TryLoad(source, scene, token) : null
        };
    }

    public bool TryGetLayerSize(Level2DLayer layer, out int width, out int height)
    {
        width = layer == Level2DLayer.Art ? Width : 0;
        height = layer == Level2DLayer.Art ? Height : 0;
        return layer == Level2DLayer.Art;
    }

    public Level2DRender? Render(Level2DLayer layer) => Render(layer, CancellationToken.None);

    internal Level2DRender? Render(Level2DLayer layer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (layer != Level2DLayer.Art) return null;
        var image = ZodiacScene.Render(_scene, token: token);
        return new Level2DRender(image.Width, image.Height, image.Rgba);
    }

    public void RenderRegion(Level2DLayer layer, int left, int top, int width, int height,
        Memory<byte> destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (layer != Level2DLayer.Art) throw new ArgumentException("This Zodiac park has only artwork.", nameof(layer));
        GbaColourSurfaceRegion.ValidateRegion(left, top, width, height, destination);
        GbaColourSurfaceRegion.ClearDestination(destination, token);
        var columns = Math.Min(width, Width - left);
        var rows = Math.Min(height, Height - top);
        if (columns <= 0 || rows <= 0) return;
        for (var y = 0; y < rows; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = destination.Span.Slice(y * width * 4, columns * 4);
            for (var x = 0; x < columns; x++)
                BinaryPrimitives.WriteUInt32LittleEndian(row[(x * 4)..], Sample(left + x, top + y));
        }
        token.ThrowIfCancellationRequested();
    }

    internal Level2DRender RenderOverview(int maxWidth, int maxHeight, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxWidth);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxHeight);
        var scale = Math.Min(1d, Math.Min((double)maxWidth / Width, (double)maxHeight / Height));
        var width = Math.Max(1, (int)Math.Round(Width * scale));
        var height = Math.Max(1, (int)Math.Round(Height * scale));
        var rgba = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var sourceY = (2 * y + 1) * Height / (2 * height);
            for (var x = 0; x < width; x++)
            {
                var sourceX = (2 * x + 1) * Width / (2 * width);
                BinaryPrimitives.WriteUInt32LittleEndian(rgba.AsSpan((y * width + x) * 4), Sample(sourceX, sourceY));
            }
        }
        token.ThrowIfCancellationRequested();
        return new Level2DRender(width, height, rgba);
    }

    private uint Sample(int x, int y)
    {
        var size = _scene.TileSize;
        var tileX = x / size;
        var tileY = y / size;
        var quad = (tileY & 1) * 2 + (tileX & 1);
        // Later planes overwrite earlier ones only where their original palette index is nonzero.
        for (var p = _scene.Planes.Count - 1; p >= 0; p--)
        {
            var plane = _scene.Planes[p];
            var meta = plane.Metatiles[tileY / 2 * plane.Width + tileX / 2];
            if (meta == 0) continue;
            var reference = _scene.TileReferences[meta * 4 + quad];
            var tile = (int)(reference & 0x3fffffff);
            if (tile == 0) continue;
            var px = (reference & 0x40000000) == 0 ? x % size : size - 1 - x % size;
            var py = (reference & 0x80000000) == 0 ? y % size : size - 1 - y % size;
            var index = ZodiacScene.ReadTilePixel(_scene, tile, px, py);
            if (index != 0) return _rgba[index];
        }
        return 0;
    }
}
