// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using Asset = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Thps4Ps2ShopCatalog.Asset;
using Artwork = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Thps4Ps2ShopCatalog.Artwork;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Appends a THPS4 float SKIN and the textures drawn by that specific PS2 part.</summary>
internal static class Thps4Ps2ShopSkin
{
    internal static void Append(ModelDocument document, Thps4Ps2ShopCatalog.Part part, int skeletonIndex,
        Thps4Ps2ShopVisibility visibility, CasPolyRemovalDocument cas, Matrix4x4[]? inverseBinds, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var skin = part.Skin;
        var boneCount = document.Skeletons[skeletonIndex].Bones.Count;
        if (skin.Bytes.Length < 16 || !Ps2SceneFile.IsPs2Scene(skin.Bytes))
        {
            throw new InvalidDataException($"'{skin.Path}' is not a PS2 scene.");
        }
        var scene = Ps2SceneFile.Parse(skin.Bytes);
        if (scene is not { MaterialVersion: 3, MeshVersion: 4, VertexVersion: 1 })
        {
            throw new InvalidDataException($"'{skin.Path}' is not a THPS4 float skin.");
        }
        var usedMaterials = new HashSet<uint>();
        foreach (var group in scene.MeshGroups)
        {
            foreach (var mesh in group.Meshes)
            {
                token.ThrowIfCancellationRequested();
                if (mesh.Vertices.Length < 3)
                {
                    continue;
                }
                if (mesh.Vertices.Any(vertex => !ValidSkin(vertex, boneCount)))
                {
                    throw new InvalidDataException($"'{skin.Path}' contains a vertex outside the selected human palette.");
                }
                if (HasSourceDraw(mesh.Vertices))
                {
                    usedMaterials.Add(mesh.MaterialChecksum);
                }
            }
        }
        var table = scene.Materials.ToLookup(material => material.Checksum);
        if (usedMaterials.Count == 0 || usedMaterials.Any(key => table[key].Count() != 1))
        {
            throw new InvalidDataException($"'{skin.Path}' does not uniquely identify its drawn materials.");
        }
        var drawnTextures = scene.Materials.Where(m => usedMaterials.Contains(m.Checksum) && m.TextureChecksum != 0)
            .Select(m => m.TextureChecksum).ToHashSet();
        var pngs = ReadTextures(part.Textures, drawnTextures, part.Artwork, token);
        // The equipped mask can hide an entire valid draw or even an entire selected part.
        // Validate the source draw and its textures first. An empty source still fails above.
        visibility.Apply(scene, cas, token);
        var slot = part.Slot switch
        {
            "skater_m_head" or "skater_f_head" => "head",
            "skater_m_torso" or "skater_f_torso" => "torso",
            "skater_m_legs" or "skater_f_legs" => "legs",
            _ => part.Slot
        };
        var firstMaterial = document.Materials.Count;
        foreach (var material in scene.Materials)
        {
            document.Materials.Add(Ps2MaterialWriter.CreateSceneMaterial(material, slot + "__"));
        }
        var firstMesh = document.Meshes.Count;
        Ps2SceneGeometryWriter.AppendScene(document, scene, key => pngs.GetValueOrDefault(key), firstMaterial,
            skeletonIndex, slot + "__skinned_mesh", inverseBinds, retainAllDraws: true, token);
        foreach (var index in document.Meshes.Skip(firstMesh).SelectMany(m => m.Primitives)
                     .Select(p => p.MaterialIndex).Distinct())
        {
            var material = scene.Materials[index - firstMaterial];
            switch ((byte)material.RegAlpha)
            {
                case 0x1A: // GS (0 - 0) * Ad + Cs.
                    break;
                case 0x44: // GS (Cs - Cd) * As + Cd, including a logo on a second UV-mapped strip.
                    document.Materials[index].AlphaMode = ModelAlphaMode.Blend;
                    break;
                default:
                    throw new InvalidDataException(
                        $"'{skin.Path}' draws unsupported PS2 shop blend 0x{(byte)material.RegAlpha:X2}.");
            }
        }
    }

    private static bool HasSourceDraw(Ps2Vertex[] vertices)
    {
        for (var i = 2; i < vertices.Length; i++)
        {
            if (!vertices[i].IsStripRestart && !ModelDocumentGeometryAdapter.IsDegenerate(
                    vertices[i - 2].Position, vertices[i - 1].Position, vertices[i].Position))
            {
                return true;
            }
        }
        return false;
    }

    private static bool ValidSkin(Ps2Vertex vertex, int count) =>
        vertex.HasSkinData &&
        ValidLane(vertex.BoneIndex0, vertex.BoneWeight0, count) &&
        ValidLane(vertex.BoneIndex1, vertex.BoneWeight1, count) &&
        ValidLane(vertex.BoneIndex2, vertex.BoneWeight2, count) &&
        MathF.Abs(vertex.BoneWeight0 + vertex.BoneWeight1 + vertex.BoneWeight2 - 1f) <= .001f;

    private static bool ValidLane(int index, float weight, int count) =>
        (uint)index < (uint)count && weight is >= 0f and <= 1f;

    private static Dictionary<uint, byte[]> ReadTextures(Asset dictionary, HashSet<uint> drawn,
        IReadOnlyList<Artwork> replacements, CancellationToken token)
    {
        if (dictionary.Bytes.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(dictionary.Bytes) != 4)
        {
            throw new InvalidDataException($"'{dictionary.Path}' is not the selected THPS4 PS2 texture dictionary.");
        }
        // Equipped eye/graphic cards can intentionally sample an entirely transparent palette entry.
        var parsed = Ps2TexFile.Parse(dictionary.Bytes, fixAllZeroAlpha: false);
        if (!parsed.Success)
        {
            throw new InvalidDataException($"'{dictionary.Path}': {parsed.ErrorMessage}");
        }
        var groups = parsed.Textures.ToLookup(texture => texture.Checksum);
        var textures = new Dictionary<uint, Ps2Texture>();
        foreach (var key in drawn)
        {
            if (groups[key].Take(2).ToArray() is not [{ Pixels: not null } image])
            {
                throw new InvalidDataException($"'{dictionary.Path}' does not supply exactly one drawn texture 0x{key:X8}.");
            }
            textures.Add(key, image);
        }
        foreach (var replacement in replacements)
        {
            token.ThrowIfCancellationRequested();
            if (Thps4ShopTextureLookup.FindSource(replacement.ReplaceTexture, groups.Contains) is not { } key)
            {
                // A stock option may already have its own artwork (e.g. Campbell's hat).
                continue;
            }
            if (groups[key].Count() != 1)
            {
                throw new InvalidDataException($"Ambiguous PS2 shop replacement target '{replacement.ReplaceTexture}'.");
            }
            if (!drawn.Contains(key))
            {
                continue;
            }
            if (replacement.Image.Bytes.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(replacement.Image.Bytes) != 2 ||
                Ps2TexFile.Parse(replacement.Image.Bytes, fixAllZeroAlpha: false)
                    is not { Success: true, Textures: [{ Pixels: not null } image] })
            {
                throw new InvalidDataException($"Cannot replace '{replacement.ReplaceTexture}' with '{replacement.Image.Path}'.");
            }
            // Replacement mutates this part's dictionary in stock selection order. Later choices win.
            textures[key] = image;
        }
        var pngs = new Dictionary<uint, byte[]>(textures.Count);
        foreach (var (key, texture) in textures)
        {
            token.ThrowIfCancellationRequested();
            pngs.Add(key, ImageWriter.WritePngToMemory(texture.Width, texture.Height, texture.Pixels!));
        }
        return pngs;
    }
}
