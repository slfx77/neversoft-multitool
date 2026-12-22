// SPDX-License-Identifier: 0BSD

using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Animation;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The files that people are made of in Disney's Extreme Skate Adventure for the GameCube.</summary>
internal sealed class DisneyNgcFiles : ThugXboxFiles
{
    /// <inheritdoc />
    internal override string NameOf(string file) => file + ".ngc";

    /// <inheritdoc />
    internal override Ps2TexResult ReadTextures(byte[] file) => DisneyNgcTexFile.Parse(file);

    /// <inheritdoc />
    internal override Ps2TexResult ReadPicture(byte[] file) => DisneyNgcTexFile.Parse(file);

    /// <inheritdoc />
    internal override SkaAnimation ReadClip(byte[] file, SkaCompressTable? table) => SkaFile.ParseLegacyExact(file, table);

    /// <inheritdoc />
    private protected override CasPolyRemovalDocument ReadHidden(byte[] file)
    {
        // The list is that of the Xbox with its words in the other byte order.
        var words = MemoryMarshal.Cast<byte, uint>(file).ToArray();
        System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(words, words);
        return base.ReadHidden(MemoryMarshal.AsBytes<uint>(words).ToArray());
    }

    private protected override (ParsedPs2Scene Layers, int Hidden) ReadSkin(
        byte[] file, CasXboxPolyRemovalEntry[] hidden, CancellationToken token) => XbxSkinLayers.Of(XbxSceneFile.Parse(file), hidden);
}
