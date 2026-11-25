// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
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
    internal static void Append(ModelDocument document, string slot, int boneCount, Asset skin, Asset dictionary,
        Thps4Ps2ShopVisibility visibility, CasPolyRemovalDocument cas, Artwork? deck, Artwork? grip,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (skin.Bytes.Length < 16 || !Ps2SceneFile.IsPs2Scene(skin.Bytes))
        {
            throw new InvalidDataException($"'{skin.Path}' is not a PS2 scene.");
        }
        var scene = Ps2SceneFile.Parse(skin.Bytes);
        if (scene is not { MaterialVersion: 3, MeshVersion: 4, VertexVersion: 1 })
        {
            throw new InvalidDataException($"'{skin.Path}' is not a THPS4 float skin.");
        }
        visibility.Apply(scene, cas, token);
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
                usedMaterials.Add(mesh.MaterialChecksum);
                if (mesh.Vertices.Any(vertex => !ValidSkin(vertex, boneCount)))
                {
                    throw new InvalidDataException($"'{skin.Path}' contains a vertex outside the selected human palette.");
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
        var pngs = ReadTextures(dictionary, drawnTextures, deck, grip, token);
        var firstMaterial = document.Materials.Count;
        foreach (var material in scene.Materials)
        {
            document.Materials.Add(Ps2MaterialWriter.CreateSceneMaterial(material, slot + "__"));
        }
        var initialTriangles = document.TriangleCount;
        Ps2SceneGeometryWriter.AppendScene(document, scene, key => pngs.GetValueOrDefault(key), firstMaterial,
            0, slot + "__skinned_mesh", token);
        if (document.TriangleCount <= initialTriangles)
        {
            throw new InvalidDataException($"'{skin.Path}' contains no drawn skinned geometry.");
        }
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
        Artwork? deck, Artwork? grip, CancellationToken token)
    {
        if (dictionary.Bytes.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(dictionary.Bytes) != 4)
        {
            throw new InvalidDataException($"'{dictionary.Path}' is not the selected THPS4 PS2 texture dictionary.");
        }
        var parsed = Ps2TexFile.Parse(dictionary.Bytes);
        if (!parsed.Success)
        {
            throw new InvalidDataException($"'{dictionary.Path}': {parsed.ErrorMessage}");
        }
        var groups = parsed.Textures.ToLookup(texture => texture.Checksum);
        var owners = groups.ToDictionary(group => group.Key, group => group.Count());
        var textures = new Dictionary<uint, Ps2Texture>();
        foreach (var key in drawn)
        {
            if (groups[key].Take(2).ToArray() is not [{ Pixels: not null } image])
            {
                throw new InvalidDataException($"'{dictionary.Path}' does not supply exactly one drawn texture 0x{key:X8}.");
            }
            textures.Add(key, image);
        }
        var deckKey = Replace(deck);
        var gripKey = Replace(grip);
        if (deckKey.HasValue && deckKey == gripKey)
        {
            throw new InvalidDataException("Deck and griptape select the same texture in the PS2 board dictionary.");
        }
        var pngs = new Dictionary<uint, byte[]>(textures.Count);
        foreach (var (key, texture) in textures)
        {
            token.ThrowIfCancellationRequested();
            pngs.Add(key, ImageWriter.WritePngToMemory(texture.Width, texture.Height, texture.Pixels!));
        }
        return pngs;

        uint? Replace(Artwork? replacement)
        {
            if (replacement is null)
            {
                return null;
            }
            token.ThrowIfCancellationRequested();
            if (Thps4ShopTextureLookup.Find(replacement.ReplaceTexture, owners, drawn) is not { } key ||
                replacement.Image.Bytes.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(replacement.Image.Bytes) != 2 ||
                Ps2TexFile.Parse(replacement.Image.Bytes) is not { Success: true, Textures: [{ Pixels: not null } image] })
            {
                throw new InvalidDataException($"Cannot replace '{replacement.ReplaceTexture}' with the selected PS2 artwork.");
            }
            textures[key] = image;
            return key;
        }
    }
}
