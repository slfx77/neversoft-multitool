// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Writes an assembled custom skater as a version-4 model and its part header.</summary>
/// <remarks>
///     The model is the one the game draws: the animated item of the front-end skeleton (anims_fe.psx: one object
///     per body part, its animation and hierarchy) with each object placing the built part of its body part, the
///     built parts' sk2def mesh names, and sk2def's texture section with the replaced textures and palettes. The
///     section's texture offsets are absolute, so they are moved to where the section now starts.
/// </remarks>
internal static class ThpsCreateSkaterWriter
{
    private const int MeshIndexOffset = 22;

    /// <summary>Writes the model.</summary>
    /// <param name="skeleton">anims_fe.psx.</param>
    /// <param name="source">sk2def.psx.</param>
    /// <param name="geometry">The built parts, in body-part order.</param>
    /// <param name="textures">sk2def's texture section with the skater's textures.</param>
    /// <exception cref="ThpsCreateAssemblyException">The skeleton does not have one object per body part.</exception>
    internal static byte[] WriteModel(PsxV4RawModel skeleton, PsxV4RawModel source, ThpsCreateGeometry geometry,
        PsxV4TextureSection textures)
    {
        var parts = geometry.Parts;
        if (skeleton.Objects.Count != parts.Count)
        {
            throw new ThpsCreateAssemblyException(
                $"The skeleton has {skeleton.Objects.Count} objects for {parts.Count} body parts.");
        }

        var meshStart = 12 + (parts.Count * PsxV4RawModel.ObjectSize) + 4 + (parts.Count * 4);
        var chunkStart = meshStart + parts.Sum(static part => part.Mesh.Bytes.Length);
        var nameStart = chunkStart + skeleton.Chunks.Sum(static chunk => 8 + chunk.Data.Length) + 4;
        var textureStart = nameStart + (parts.Count * 4);
        var data = new byte[textureStart + textures.Length];
        var span = data.AsSpan();
        BinaryPrimitives.WriteUInt32LittleEndian(span, PsxV4RawModel.Version);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)chunkStart);
        BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)parts.Count);
        var cursor = 12;
        for (var i = 0; i < parts.Count; i++, cursor += PsxV4RawModel.ObjectSize)
        {
            skeleton.Objects[i].CopyTo(span[cursor..]);
            BinaryPrimitives.WriteUInt16LittleEndian(span[(cursor + MeshIndexOffset)..], (ushort)i);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span[cursor..], (uint)parts.Count);
        var mesh = meshStart;
        for (var i = 0; i < parts.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[(cursor + 4 + (i * 4))..], (uint)mesh);
            parts[i].Mesh.Bytes.CopyTo(span[mesh..]);
            mesh += parts[i].Mesh.Bytes.Length;
        }

        cursor = chunkStart;
        foreach (var chunk in skeleton.Chunks)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[cursor..], chunk.Tag);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(cursor + 4)..], (uint)chunk.Data.Length);
            chunk.Data.CopyTo(span[(cursor + 8)..]);
            cursor += 8 + chunk.Data.Length;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span[cursor..], PsxV4RawModel.ChunkEnd);
        for (var i = 0; i < parts.Count; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[(nameStart + (i * 4))..], source.MeshNameHashes[parts[i].Source.Index]);
        }

        textures.WriteTo(span[textureStart..], textureStart);
        return data;
    }

    /// <summary>Writes the part header the model converter names bones from, in the shape of the game's headers.</summary>
    /// <param name="stem">The model's file stem.</param>
    /// <param name="skeleton">anims_fe.psx, whose hierarchy chunk gives each object's parent.</param>
    /// <param name="geometry">The built parts.</param>
    internal static string WriteHeader(string stem, PsxV4RawModel skeleton, ThpsCreateGeometry geometry)
    {
        var hierarchy = skeleton.Chunk(PsxV4RawModel.HierarchyTag) ?? [];
        var prefix = new string([.. stem.ToUpperInvariant().Select(static c => char.IsAsciiLetterOrDigit(c) ? c : '_')]);
        var text = new StringBuilder();
        text.Append("#ifndef _").Append(prefix).Append("_PSH\n#define _").Append(prefix).Append("_PSH\n");
        for (var i = 0; i < geometry.Parts.Count; i++)
        {
            var parent = (i * 2) + 2 <= hierarchy.Length ? BinaryPrimitives.ReadUInt16LittleEndian(hierarchy.AsSpan(i * 2)) : i;
            var parentName = parent == i || parent >= geometry.Parts.Count ? "Scene Root" : geometry.Parts[parent].Source.Name;
            text.Append("#define ").Append(prefix).Append("PART_").Append(geometry.Parts[i].Source.Name.ToUpperInvariant())
                .Append("\t\t\t").Append(i).Append("\n//   parent: ").Append(parentName).Append("\n\n");
        }

        return text.Append("#endif\n").ToString();
    }
}
