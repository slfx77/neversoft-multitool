// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The files that people are made of in Underground 2 on the Xbox and on Windows.</summary>
internal sealed class ThugXbxFiles : ThugXboxFiles
{
    /// <inheritdoc />
    internal override string NameOf(string file) => file + ".xbx";

    /// <inheritdoc />
    internal override Ps2TexResult ReadTextures(byte[] file) => XbxTexFile.Parse(file);

    /// <inheritdoc />
    internal override Ps2TexResult ReadPicture(byte[] file) => XbxImgFile.Parse(file);

    /// <inheritdoc />
    internal override SkaAnimation ReadClip(byte[] file, SkaCompressTable? table) => SkaFile.ParseLegacyExact(file, table);

    private protected override (ParsedPs2Scene Layers, int Hidden) ReadSkin(
        byte[] file, CasXboxPolyRemovalEntry[] hidden, CancellationToken token) => XbxSkinLayers.Of(XbxSceneFile.Parse(file), hidden);
}
