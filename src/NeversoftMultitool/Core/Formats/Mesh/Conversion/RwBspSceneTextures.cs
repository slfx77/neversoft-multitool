using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Shares the retained dictionary object across batches and copies its authored mip chain into the scene.</summary>
internal sealed class RwBspSceneTextures
{
    private readonly Dictionary<RwPs2NativeTexture, int> _indices = new(ReferenceEqualityComparer.Instance);
    internal List<SceneImage> Images { get; } = [];
    internal List<SceneSampler> Samplers { get; } = [];

    internal SceneTextureBinding Bind(RwPs2NativeTexture raster, RwTextureSampler sampler, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_indices.TryGetValue(raster, out var image))
        {
            if (((raster.Tex1Low >> 2) & 7) != Math.Max(0, raster.MipChain.Count - 1))
                throw new InvalidDataException($"Incomplete original WORLD texture levels for '{raster.Name}'.");
            var lower = new List<SceneImageMipLevel>();
            foreach (var mip in raster.MipChain.Skip(1))
            {
                var encoded = Encode(raster.ComponentEncoding, mip.Width, mip.Height, mip.Pixels, token);
                lower.Add(new SceneImageMipLevel(mip.Width, mip.Height, encoded));
            }
            image = Images.Count;
            Images.Add(new SceneImage(raster.Name,
                Encode(raster.ComponentEncoding, raster.Width, raster.Height, raster.Pixels, token), mipLevels: lower));
            _indices.Add(raster, image);
        }
        var min = sampler.FilterMode switch
        {
            1 => SceneTextureFilter.Nearest,
            2 => SceneTextureFilter.Linear,
            6 => raster.MipChain.Count > 1 ? SceneTextureFilter.LinearMipmapLinear : SceneTextureFilter.Linear,
            _ => throw new NotSupportedException($"Unsupported WORLD texture filter {sampler.FilterMode} for '{raster.Name}'.")
        };
        var mag = min == SceneTextureFilter.Nearest ? SceneTextureFilter.Nearest : SceneTextureFilter.Linear;
        var value = new SceneSampler(Wrap(sampler.AddressU), Wrap(sampler.AddressV), min, mag);
        var index = Samplers.IndexOf(value);
        if (index < 0)
        {
            index = Samplers.Count;
            Samplers.Add(value);
        }
        return new SceneTextureBinding(image, index);
    }

    private static SceneTextureWrap Wrap(byte address) => address switch
    {
        1 => SceneTextureWrap.Repeat,
        3 => SceneTextureWrap.ClampToEdge,
        _ => throw new NotSupportedException($"Unsupported WORLD texture addressing mode {address}.")
    };

    private static byte[] Encode(RwPs2TextureComponentEncoding encoding, int width, int height,
        ReadOnlyMemory<byte> source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (width <= 0 || height <= 0 || source.Length != (long)width * height * 4)
            throw new InvalidDataException("WORLD texture data does not cover the declared dimensions.");
        var pixels = source.ToArray();
        if (encoding == RwPs2TextureComponentEncoding.Rgb5A1)
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
                pixels[i] <<= 3;
                pixels[i + 1] <<= 3;
                pixels[i + 2] <<= 3;
                pixels[i + 3] *= 128;
            }
        }
        else if (encoding != RwPs2TextureComponentEncoding.Rgba8)
            throw new NotSupportedException($"Unsupported WORLD texture encoding {encoding}.");
        return PngExporter.Encode(new DecodedImage(width, height, pixels), token);
    }
}
