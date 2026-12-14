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

        var objects = new byte[parts.Count][];
        for (var i = 0; i < parts.Count; i++)
        {
            objects[i] = (byte[])skeleton.Objects[i].Clone();
            BinaryPrimitives.WriteUInt16LittleEndian(objects[i].AsSpan(MeshIndexOffset), (ushort)i);
        }

        var meshes = parts.Select(static part => part.Mesh).ToArray();
        var names = parts.Select(part => source.MeshNameHashes[part.Source.Index]).ToArray();
        return PsxV4ModelWriter.Write(objects, meshes, skeleton.Chunks, names, textures);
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
