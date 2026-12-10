// SPDX-License-Identifier: 0BSD
using System.Runtime.CompilerServices;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The library a PS1 texture was decoded from, and the checksum that named it there.</summary>
/// <param name="Library">The library's bytes, as the texture provider read them; neither changed nor copied.</param>
/// <param name="Checksum">The texture's name checksum.</param>
internal sealed record PsxTextureOrigin(byte[] Library, uint Checksum);

/// <summary>
///     Which library each texture of a PS1 document was decoded from, kept beside the document like
///     <see cref="PsxPacketQuadTable" />, so a reader can look at the texture's CLUT and texel indices again.
/// </summary>
/// <remarks>
///     <para>
///         The texture provider remembers the library of each decoded image it returns
///         (<see cref="Remember" />); the material writer carries that to the document texture it adds
///         (<see cref="Carry" />). Both hold references only: the provider already holds its libraries in memory.
///     </para>
///     <para>
///         The N-Gage level route reads it to tell which textures the port's fast-path colour key draws as the decoder
///         does (<see cref="NgageClutKeys" />); nothing else reads it.
///     </para>
/// </remarks>
internal sealed class PsxTextureOriginTable
{
    private static readonly ConditionalWeakTable<byte[], PsxTextureOrigin> Decoded = new();

    private readonly Dictionary<int, List<PsxTextureOrigin>> _byTexture = [];
    private readonly Lock _gate = new();

    /// <summary>Remembers where a decoded image came from, for as long as the image's bytes live.</summary>
    /// <param name="png">The image the provider returns.</param>
    /// <param name="library">The library the image was decoded from.</param>
    /// <param name="checksum">The checksum it was found under.</param>
    internal static void Remember(byte[] png, byte[] library, uint checksum)
    {
        ArgumentNullException.ThrowIfNull(png);
        ArgumentNullException.ThrowIfNull(library);
        Decoded.AddOrUpdate(png, new PsxTextureOrigin(library, checksum));
    }

    /// <summary>Records the origin of a provider's image under the document texture it became.</summary>
    /// <param name="document">The document being written.</param>
    /// <param name="png">The image the provider returned.</param>
    /// <param name="textureIndex">The document texture added for it.</param>
    internal static void Carry(ModelDocument document, byte[] png, int textureIndex)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(png);
        if (document.NativeSource is PsxNativeSource native && Decoded.TryGetValue(png, out var origin))
        {
            native.TextureOrigins.Add(textureIndex, origin);
        }
    }

    /// <summary>Adds an origin of a document texture; one texture can stand for equal decodes from several libraries.</summary>
    /// <param name="textureIndex">The document texture.</param>
    /// <param name="origin">Where it was decoded from.</param>
    internal void Add(int textureIndex, PsxTextureOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        lock (_gate)
        {
            if (!_byTexture.TryGetValue(textureIndex, out var origins))
            {
                origins = [];
                _byTexture[textureIndex] = origins;
            }

            if (!origins.Contains(origin))
            {
                origins.Add(origin);
            }
        }
    }

    /// <summary>The origins of a document texture, or none when the provider did not remember it.</summary>
    /// <param name="textureIndex">The document texture.</param>
    /// <returns>The origins, in the order they were added.</returns>
    internal IReadOnlyList<PsxTextureOrigin> Find(int textureIndex)
    {
        lock (_gate)
        {
            return _byTexture.TryGetValue(textureIndex, out var origins) ? [.. origins] : [];
        }
    }
}
