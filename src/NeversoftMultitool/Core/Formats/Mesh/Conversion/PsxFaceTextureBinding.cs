// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Decides which texture each PSX level face binds, for one writer pass over one file.</summary>
/// <remarks>
///     The engine finds a face's texture by its full 32-bit checksum in a hash table where 0 is an ordinary key,
///     and uploads the first texture record, in record order, whose name slot holds that checksum. A face whose
///     checksum is 0 therefore binds the record named 0 when one exists. Only when no record resolves 0 does the
///     face keep the untextured stand-in it has always had; a nonzero checksum keeps its own identifier whether or
///     not an image resolves, as before.
/// </remarks>
/// <param name="provider">Resolves a checksum to its prepared image, or null when there is no resolver.</param>
internal sealed class PsxFaceTextureBinding(MeshChecksumTextureResolver? provider)
{
    private bool _checksumZeroProbed;
    private byte[]? _checksumZeroImage;
    private MeshChecksumTextureResolver? _resolver;

    /// <summary>The resolver materials use; it answers checksum 0 from the single probe this binding makes.</summary>
    internal MeshChecksumTextureResolver? Resolver => provider is null ? null : (_resolver ??= Resolve);

    /// <summary>The texture the face binds, or null when it binds none.</summary>
    /// <param name="face">A parsed face.</param>
    /// <returns>
    ///     The face's checksum; null when the face has no texture, its index is past the table, or its checksum is
    ///     0 and no record resolves 0.
    /// </returns>
    internal uint? TextureIdFor(PsxFace face)
    {
        if (face.TextureId is not { } id)
        {
            return null;
        }

        return id != 0 || ChecksumZeroImage() is not null ? id : null;
    }

    /// <summary>The material key for one face.</summary>
    /// <param name="face">A parsed face.</param>
    /// <returns>The bound texture with the face's blend and culling state.</returns>
    internal PsxMaterialKey MaterialKey(PsxFace face)
    {
        return new PsxMaterialKey(TextureIdFor(face), face.IsSemiTransparent, face.IsDoubleSided, face.BlendRate);
    }

    private byte[]? Resolve(uint textureChecksum)
    {
        return textureChecksum == 0 ? ChecksumZeroImage() : provider?.Invoke(textureChecksum);
    }

    private byte[]? ChecksumZeroImage()
    {
        if (!_checksumZeroProbed)
        {
            _checksumZeroImage = provider?.Invoke(0);
            _checksumZeroProbed = true;
        }

        return _checksumZeroImage;
    }
}
