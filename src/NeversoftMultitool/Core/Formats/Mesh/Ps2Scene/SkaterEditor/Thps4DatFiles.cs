// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The files that people are made of in THPS4 on Windows.</summary>
internal sealed class Thps4DatFiles : ThugXboxFiles
{
    // The kind is a part of the name: x.skin is xskin.dat. A name that is too long was cut first, when it was still x.skin.dat.
    /// <inheritdoc />
    internal override string NameOf(string file)
    {
        var extension = Path.GetExtension(file);
        return Thps4PcDatName.SpellPath(file[..^extension.Length], extension.TrimStart('.'));
    }

    /// <inheritdoc />
    internal override Ps2TexResult ReadTextures(byte[] file) => Thps4PcDatTextureFile.Parse(file);

    /// <inheritdoc />
    internal override Ps2TexResult ReadPicture(byte[] file) => Thps4PcDatImageFile.Parse(file);

    /// <inheritdoc />
    internal override SkaAnimation ReadClip(byte[] file, SkaCompressTable? table) => Thps4PcDatAnimationFile.ParseExact(file, table);

    private protected override (ParsedPs2Scene Layers, int Hidden) ReadSkin(
        byte[] file, CasXboxPolyRemovalEntry[] hidden, CancellationToken token)
    {
        // The list numbers the corners of a mesh as the file has them, so the faces go while it is read.
        var faces = Thps4PcCasOutfit.Faces(hidden);
        var skin = Thps4PcDatSceneFile.Parse(file, faces.Length == 0 ? null : new Thps4PcCasBinding(faces), token);
        return (XbxSkinLayers.Of(skin, []).Layers, faces.Length);
    }
}
