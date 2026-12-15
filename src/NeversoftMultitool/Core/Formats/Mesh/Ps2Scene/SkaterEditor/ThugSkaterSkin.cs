// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Texture;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Adds one part of a skater to a model, with the pictures, colours and placements the skater has.</summary>
/// <param name="document">The model, whose first skeleton is the skater's rig.</param>
/// <param name="recipe">What the skater is built from.</param>
/// <param name="inverseBinds">The rig's inverse bind matrices, after scaling.</param>
internal sealed class ThugSkaterSkin(ModelDocument document, ThugSkaterRecipe recipe, Matrix4x4[] inverseBinds)
{
    // A repeating picture's coordinates are fixed-point texels, and the game moves them by 64 texels where it moves
    // the others by one whole picture.
    private const float RepeatingUnit = 64;

    internal void Append(ThugSkaterRecipe.Part part, string name, ParsedPs2Scene scene, ThugSkaterTextures textures)
    {
        var mesh = new ModelMesh { Name = name };
        var materials = scene.Materials.ToLookup(material => material.Checksum);
        foreach (var layer in scene.MeshGroups.SelectMany(group => group.Meshes).Where(layer => layer.Vertices.Length >= 3))
        {
            var material = materials[layer.MaterialChecksum].FirstOrDefault()
                ?? throw new InvalidDataException($"'{name}' draws with a material it does not have.");
            var texture = textures.Find(material.TextureChecksum);
            if (texture is not null && ThugSkaterTextures.IsBlank(texture))
            {
                continue;
            }

            var colour = layer.MeshFlags.HasFlag(Ps2MeshFlags.ColorLocked)
                ? null
                : recipe.Colour(part, layer.MaterialName, layer.Pass);
            var placement = recipe.Placement(layer.MaterialName, layer.Pass);
            Ps2SceneGeometryWriter.AddPs2StripPrimitive(mesh, "strip", AddMaterial(name, material, layer, texture, colour),
                placement is { } change ? Move(layer.Vertices, InTextureSpace(change, material, texture)) : layer.Vertices,
                startsOnOddOutputSlot: false, dedup: null, preserveVertexAlpha: true, bakeVertexColorsToWhite: false,
                skeletonIndex: 0, orientToStoredNormals: false, inverseBinds);
        }

        if (mesh.Primitives.Count > 0)
        {
            ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
        }
    }

    private int AddMaterial(string part, Ps2Material native, Ps2Mesh layer, Ps2Texture? texture, Vector3? colour)
    {
        var material = Ps2MaterialWriter.CreateSceneMaterial(native, part + "__");
        byte[]? picture = null;
        if (texture is not null)
        {
            var pixels = colour is { } tint ? ThugSkaterTextures.Paint(texture.Pixels!, tint) : texture.Pixels!;
            picture = ImageWriter.WritePngToMemory(texture.Width, texture.Height, pixels);
        }
        else if (colour is { } tint)
        {
            material.BaseColor = new Vector4(Vector3.Min(tint, Vector3.One), 1);
        }

        Ps2MaterialWriter.ApplyPs2Material(document, material, native, _ => picture);
        if (layer.Pass > 0 && !native.IsOpaqueBlend)
        {
            // A later layer lies exactly on the one below it.
            material.AlphaMode = ModelAlphaMode.Blend;
        }

        return ModelDocumentGeometryAdapter.AddMaterial(document, material);
    }

    private static Matrix3x2 InTextureSpace(Matrix3x2 change, Ps2Material material, Ps2Texture? texture)
    {
        if (texture is null || (material.ClampU && material.ClampV))
        {
            return change;
        }

        var unit = new Vector2(texture.Width, texture.Height) / RepeatingUnit;
        return Matrix3x2.CreateScale(unit) * change * Matrix3x2.CreateScale(Vector2.One / unit);
    }

    private static Ps2Vertex[] Move(Ps2Vertex[] vertices, Matrix3x2 change) =>
    [
        .. vertices.Select(vertex =>
        {
            var uv = Vector2.Transform(new Vector2(vertex.U, vertex.V), change);
            return new Ps2Vertex(vertex.Position, vertex.Normal, vertex.R, vertex.G, vertex.B, vertex.A, uv.X, uv.Y,
                vertex.HasNormal, vertex.HasColor, vertex.HasUV, vertex.IsStripRestart, vertex.BoneIndex0, vertex.BoneIndex1,
                vertex.BoneIndex2, vertex.BoneWeight0, vertex.BoneWeight1, vertex.BoneWeight2, vertex.HasSkinData);
        })
    ];
}
