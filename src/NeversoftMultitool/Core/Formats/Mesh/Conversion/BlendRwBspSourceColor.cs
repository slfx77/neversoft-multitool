// SPDX-License-Identifier: 0BSD
using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Texture.RenderWare;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Source raster and sampler for an opaque, textured Foundry WORLD material.</summary>
internal sealed record BlendRwBspSourceColor(string TextureName, string PngPath, bool Nearest, bool Clamp)
{
    internal static void WriteMaterials(ZipArchive archive, ModelDocument document,
        List<BlendMaterialManifest> materials, CancellationToken cancellationToken)
    {
        if (document.NativeSource is not RenderWareBspNativeSource { Sky: null, LoadedDraws: { } draws } source ||
            !document.NativeMetadata.OfType<Thps3Ps2LevelCompositionMetadata>().Any(static level =>
                RenderWareBspNativeSource.IsFoundryLoad(level.LevelAssetPath, level.SkyAssetPath)))
        {
            return;
        }

        // The main WORLD owns the first material table when there is no sky; startup props follow it.
        var programs = RwBspMaterialProgram.Prepare(source, cancellationToken);
        var textureAlpha = new Dictionary<RwPs2NativeTexture, byte>(ReferenceEqualityComparer.Instance);
        var embedded = new Dictionary<RwPs2NativeTexture, string>(ReferenceEqualityComparer.Instance);
        foreach (var draw in draws)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var index = draw.Material.MaterialIndex;
            var program = programs[index];
            if (program is not
                {
                    UnsupportedReason: null,
                    Queue: { LatePhase: false, MasksDepthWrites: false },
                    Rgb: RwBspColorEquation.SourceColor,
                    Material: { R: 128, G: 128, B: 128, A: 255, Ambient: 1, Specular: 1, Diffuse: 1 },
                    Uv.Mode: RwBspUvMode.Stationary,
                    MaximumMipLevel: 0,
                    Raster: { ComponentEncoding: RwPs2TextureComponentEncoding.Rgba8 } raster,
                    Sampler: { FilterMode: 1 or 2 } sampler
                } || sampler.AddressU != sampler.AddressV)
            {
                continue;
            }

            if (!textureAlpha.TryGetValue(raster, out var minimum))
            {
                minimum = MinimumTextureAlpha(raster.Pixels.Span, cancellationToken);
                textureAlpha.Add(raster, minimum);
            }
            if (!CanUseOpaqueShader(draw, minimum, cancellationToken))
            {
                continue;
            }

            if (!embedded.TryGetValue(raster, out var path))
            {
                path = $"textures/rw_world_{index:D4}.png";
                var image = new DecodedImage(raster.Width, raster.Height, raster.Pixels);
                using var stream = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
                PngExporter.WriteAsync(image, stream, cancellationToken).GetAwaiter().GetResult();
                embedded.Add(raster, path);
            }
            materials[index].RwBspSourceColor = new(raster.Name, path, sampler.FilterMode == 1, sampler.AddressU == 3);
        }
    }

    private static byte MinimumTextureAlpha(ReadOnlySpan<byte> pixels, CancellationToken cancellationToken)
    {
        var minimum = byte.MaxValue;
        for (var i = 3; i < pixels.Length; i += 4)
        {
            if ((i & 4095) == 3) cancellationToken.ThrowIfCancellationRequested();
            minimum = Math.Min(minimum, pixels[i]);
        }
        return minimum;
    }

    private static bool CanUseOpaqueShader(RwBspMaterialBucket draw, byte textureAlpha, CancellationToken cancellationToken)
    {
        if (textureAlpha == 0)
        {
            return false;
        }
        foreach (var batch in draw.Batches)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var colors = batch.Sector.Colors;
            var uv0 = batch.Sector.UVs;
            var pointCount = batch.Sector.Vertices.Length;
            if (colors is null || uv0 is null || colors.Length != pointCount || uv0.Length != pointCount)
            {
                return false;
            }
            for (var corner = 0; corner < batch.TriangleCorners.Length; corner++)
            {
                var point = batch.GetVertexIndex(corner);
                if (!float.IsFinite(uv0[point].X) || !float.IsFinite(uv0[point].Y))
                {
                    return false;
                }

                // Both point and bilinear sampling preserve the lower bound on source alpha.
                // The GS modulates by 1/128, truncates, then discards zero under the WORLD TEST.
                if (textureAlpha * colors[point].A < 128)
                {
                    return false;
                }
            }
        }
        return true;
    }
}
