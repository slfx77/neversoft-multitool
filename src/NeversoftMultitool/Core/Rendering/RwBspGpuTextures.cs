using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.GsDump;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Retains the original WORLD rasters and their offsets in the GS texture upload.</summary>
internal sealed class RwBspGpuTextures
{
    private readonly Dictionary<RwPs2NativeTexture, (GsTexture Texture, uint Offset)> _textures =
        new(ReferenceEqualityComparer.Instance);

    internal RwBspGpuTextures(IReadOnlyList<RwBspMaterialProgram> materials, IReadOnlyList<RwBspStartupDraw> startupDraws,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(materials);
        token.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        foreach (var material in materials)
        {
            token.ThrowIfCancellationRequested();
            if (material.UnsupportedReason is not null || material.Raster is not { } raster)
            {
                continue;
            }

            Append(buffer, raster, material.MaximumMipLevel, token);
        }
        foreach (var draw in startupDraws)
        {
            token.ThrowIfCancellationRequested();
            var raster = draw.Raster;
            Append(buffer, raster, (int)((raster.Tex1Low >> 2) & 7), token);
        }

        token.ThrowIfCancellationRequested();
        TextureBytes = buffer.Length == 0
            ? new byte[sizeof(uint)] : buffer.GetBuffer().AsMemory(0, checked((int)buffer.Length));
    }

    internal ReadOnlyMemory<byte> TextureBytes { get; }

    internal (GsTexture Texture, uint Offset) Get(RwPs2NativeTexture raster) => _textures[raster];

    private void Append(MemoryStream buffer, RwPs2NativeTexture raster, int maximumMipLevel, CancellationToken token)
    {
        if (_textures.ContainsKey(raster))
        {
            return;
        }

        var texture = ReadTexture(raster, maximumMipLevel, token);
        var record = ThawWorldzoneTextureUpload.Pack(texture, token);
        if (buffer.Length + record.Length > Array.MaxLength)
        {
            throw new InvalidDataException("Foundry textures exceed the GPU upload capacity.");
        }

        _textures.Add(raster, (texture, (uint)buffer.Length));
        buffer.Write(record);
    }

    private static GsTexture ReadTexture(RwPs2NativeTexture raster, int maximumMipLevel, CancellationToken token)
    {
        var levels = raster.MipChain;
        if (maximumMipLevel != Math.Max(0, levels.Count - 1))
        {
            throw new InvalidDataException($"Incomplete original WORLD texture levels for '{raster.Name}'.");
        }

        if (levels.Count > 0)
        {
            var first = levels[0];
            if (first.Width != raster.Width || first.Height != raster.Height ||
                (!first.Pixels.Equals(raster.Pixels) && !first.Pixels.Span.SequenceEqual(raster.Pixels.Span)))
            {
                throw new InvalidDataException($"Conflicting WORLD base texture for '{raster.Name}'.");
            }
        }

        var lower = new GsTexture[maximumMipLevel];
        for (var level = 1; level <= maximumMipLevel; level++)
        {
            var mip = levels[level];
            if (mip.Width != Math.Max(1, raster.Width >> level) || mip.Height != Math.Max(1, raster.Height >> level))
            {
                throw new InvalidDataException($"Unexpected WORLD mip dimensions for '{raster.Name}' at level {level}.");
            }

            lower[level - 1] = ReadLevel(raster, mip.Width, mip.Height, mip.Pixels, token);
        }

        return ReadLevel(raster, raster.Width, raster.Height, raster.Pixels, token) with { Mipmaps = lower };
    }

    private static GsTexture ReadLevel(RwPs2NativeTexture raster, int width, int height,
        ReadOnlyMemory<byte> source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || source.Length % 4 != 0 || (long)width * height != source.Length / 4)
        {
            throw new InvalidDataException($"Incomplete WORLD texture pixels for '{raster.Name}'.");
        }

        if (raster.ComponentEncoding == RwPs2TextureComponentEncoding.Rgba8)
        {
            var bytes = MemoryMarshal.TryGetArray(source, out var segment) && segment.Array is { } array &&
                        array.Length == source.Length ? array : source.ToArray();
            return new GsTexture(width, height, bytes);
        }

        if (raster.ComponentEncoding != RwPs2TextureComponentEncoding.Rgb5A1)
        {
            throw new InvalidDataException($"Unknown WORLD texture encoding {raster.ComponentEncoding}.");
        }

        var pixels = source.ToArray();
        for (var i = 0; i < pixels.Length; i += 4)
        {
            if ((i & 4095) == 0)
            {
                token.ThrowIfCancellationRequested();
            }

            if ((pixels[i] | pixels[i + 1] | pixels[i + 2]) > 31 || pixels[i + 3] > 1)
            {
                throw new InvalidDataException($"Invalid RGB5A1 WORLD texture components for '{raster.Name}'.");
            }

            // The original TEXA selects 0 or 128 from the stored alpha bit, with AEM disabled.
            pixels[i] <<= 3;
            pixels[i + 1] <<= 3;
            pixels[i + 2] <<= 3;
            pixels[i + 3] <<= 7;
        }

        return new GsTexture(width, height, pixels);
    }
}
