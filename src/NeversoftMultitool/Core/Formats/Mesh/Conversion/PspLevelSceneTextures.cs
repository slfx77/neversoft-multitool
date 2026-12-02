// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Copies the PSP level viewer's image and sampler projection without regenerating authored mip levels.</summary>
/// <remarks>
/// The caller admits level materials separately. Native GE model materials can declare per-material filters and
/// require a different binding policy. Level materials use the ordinary glTF sampler defaults, as installed by
/// GLTFLoader, and the existing authored-mip viewer replaces only their image ladder. This is not GE LOD arithmetic.
/// </remarks>
internal static class PspLevelSceneTextures
{
    /// <summary>Snapshots images and samplers in the original texture-slot order, including independent equal bases.</summary>
    /// <param name="document">The stable prepared level document; no source handles are acquired or retained.</param>
    /// <param name="token">Cancels before and between bounded texture/mip copies.</param>
    /// <returns>Owned lists with image and sampler indices equal to each original texture index.</returns>
    /// <exception cref="ArgumentNullException">The document is null.</exception>
    /// <exception cref="InvalidDataException">An authored chain or wrap declaration is inconsistent.</exception>
    /// <exception cref="OperationCanceledException">The copy is canceled before publication.</exception>
    /// <remarks>Time and space are linear in retained encoded image bytes; first PNG access can encode decoded source mips.</remarks>
    internal static (List<SceneImage> Images, List<SceneSampler> Samplers) Copy(
        ModelDocument document, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(document);
        token.ThrowIfCancellationRequested();
        var images = new List<SceneImage>(document.Textures.Count);
        var samplers = new List<SceneSampler>(document.Textures.Count);
        foreach (var texture in document.Textures)
        {
            images.Add(new SceneImage(texture.Name, texture.PngBytes, mipLevels: CopyLowerMipLevels(texture, token)));
            // GltfModelExporter emits NEAREST/NEAREST only for NearestFilter. Otherwise GLTFLoader uses
            // linear magnification and trilinear minification; Automatic in Shared would sample level zero only.
            var min = texture.NearestFilter ? SceneTextureFilter.Nearest : SceneTextureFilter.LinearMipmapLinear;
            if (!texture.NearestFilter && texture.NativePspMipLevels is { Count: 1 })
            {
                // Three allocates exactly the supplied mip count, including a base-only authored chain.
                // Shared otherwise treats an empty lower list as permission to generate a complete ladder.
                min = SceneTextureFilter.Linear;
            }
            samplers.Add(new SceneSampler(Wrap(texture.WrapU), Wrap(texture.WrapV), min,
                texture.NearestFilter ? SceneTextureFilter.Nearest : SceneTextureFilter.Linear));
        }
        token.ThrowIfCancellationRequested();
        return (images, samplers);
    }

    /// <summary>Copies the authored levels after mip zero for a validated PSP texture slot.</summary>
    internal static IReadOnlyList<SceneImageMipLevel> CopyLowerMipLevels(ModelTexture texture, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PspGeMipChainExport.Validate(texture);
        var lower = new List<SceneImageMipLevel>();
        if (texture.NativePspMipLevels is { } levels)
        {
            for (var index = 1; index < levels.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                if (levels[index - 1] is { Width: 1, Height: 1 })
                {
                    throw new InvalidDataException("PSP authored mip levels continue beyond the one-pixel tail.");
                }
                var level = levels[index];
                lower.Add(new SceneImageMipLevel(level.Width, level.Height, level.GetPngBytes()));
            }
        }
        return lower;
    }

    /// <summary>Preserves the already interpreted wrap mode without guessing an unknown declaration.</summary>
    /// <param name="wrap">Prepared texture addressing.</param>
    /// <returns>The equivalent native sampler addressing.</returns>
    /// <exception cref="InvalidDataException">The wrap value is unknown.</exception>
    private static SceneTextureWrap Wrap(ModelTextureWrap wrap) => wrap switch
    {
        ModelTextureWrap.Repeat => SceneTextureWrap.Repeat,
        ModelTextureWrap.ClampToEdge => SceneTextureWrap.ClampToEdge,
        ModelTextureWrap.MirroredRepeat => SceneTextureWrap.MirroredRepeat,
        _ => throw new InvalidDataException("Unsupported PSP level texture wrapping.")
    };
}
