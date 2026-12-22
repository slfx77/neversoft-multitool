// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>One of the scenes a PS2 level is made of, with its own textures.</summary>
/// <param name="Scene">The scene.</param>
/// <param name="Textures">Finds a texture by checksum.</param>
/// <param name="Tex0">Finds a texture's checksum by where the scene expects it in video memory, for meshes that do not name theirs.</param>
internal sealed record Ps2GeomLayer(Ps2GeomScene Scene, MeshChecksumTextureResolver? Textures, Ps2Tex0ChecksumResolver? Tex0)
{
    /// <summary>Reads a scene and its textures.</summary>
    internal static Ps2GeomLayer Read(byte[] scene, byte[] textures)
    {
        var parsed = Ps2GeomFile.Parse(scene);
        return new Ps2GeomLayer(parsed, MeshCompanionResolver.BuildPs2TextureProvider(textures, keepTransparent: true),
            parsed.Leaves.Exists(static leaf => leaf.TextureChecksum == 0)
                ? MeshModelParser.BuildPs2GeomTex0Resolver(textures)
                : null);
    }

    /// <summary>Reads a scene and its textures as American Wasteland stores them in a package.</summary>
    /// <param name="scene">The scene.</param>
    /// <param name="textures">Its textures.</param>
    internal static Ps2GeomLayer ReadPackaged(byte[] scene, byte[] textures) => new(Ps2GeomFile.ParsePakMdl(scene),
        MeshCompanionResolver.BuildPs2TextureProvider(textures, true), MeshModelParser.BuildPs2GeomTex0Resolver(textures));

    /// <summary>Adds the scene to a level.</summary>
    /// <param name="document">The level.</param>
    /// <param name="prefix">Keeps the names of this scene's meshes, materials and textures apart from the others'.</param>
    /// <param name="metadata">What every mesh of the scene is marked with, or null.</param>
    /// <param name="token">Cancels the work.</param>
    internal void AppendTo(ModelDocument document, string prefix, NativeRenderMetadata? metadata, CancellationToken token) =>
        Ps2SceneGeometryWriter.PopulatePs2GeomCancellable(document, Scene, Textures, Tex0,
            MeshModelParser.AppendPs2GeomMaterials(document, Scene, Tex0, prefix, token), prefix, metadata, prefix, token);
}
