// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The files that people are made of in American Wasteland on Windows.</summary>
/// <remarks>
///     A skin has the list of the faces that parts hide on each other at its end. The first word of the file, counted from behind
///     the file's header, says where. The list begins with a word for the version, the groups of faces that the part takes away,
///     the number of records and where they begin. A record is that of Underground 2's lists and an empty word.
/// </remarks>
internal sealed class ThawWpcFiles : ThugXboxFiles
{
    private const int FileHeader = 32;
    private const int ListHeader = 16;
    private const int RecordSize = 16;

    /// <inheritdoc />
    internal override string NameOf(string file) => file + ".wpc";

    /// <inheritdoc />
    internal override Ps2TexResult ReadTextures(byte[] file) => ThawTexFile.Parse(file);

    /// <inheritdoc />
    internal override Ps2TexResult ReadPicture(byte[] file) => ThawImgFile.Parse(file);

    /// <inheritdoc />
    internal override SkaAnimation ReadClip(byte[] file, SkaCompressTable? table) => SkaFile.Parse(file, table);

    /// <summary>Reads the list at the end of a skin.</summary>
    /// <param name="skin">The skin.</param>
    /// <returns>The groups of faces that the part takes away from the whole outfit, and its own faces that others can take away.</returns>
    /// <exception cref="InvalidDataException">The list does not end with the file.</exception>
    internal static (uint Removed, CasXboxPolyRemovalEntry[] Faces) ReadList(ReadOnlySpan<byte> skin)
    {
        var start = (long)Word(skin, 0) + FileHeader;
        if (start + ListHeader > skin.Length)
        {
            throw new InvalidDataException("The skin has no list of hidden faces.");
        }

        var list = skin[(int)start..];
        var records = Word(list, 12);
        var faces = new CasXboxPolyRemovalEntry[Math.Min(Word(list, 8), (uint)list.Length)];
        if (records + ((long)faces.Length * RecordSize) != list.Length)
        {
            throw new InvalidDataException("The list of hidden faces does not end with the skin.");
        }

        for (var i = 0; i < faces.Length; i++)
        {
            var record = list[((int)records + (i * RecordSize))..];
            faces[i] = new CasXboxPolyRemovalEntry(Word(record, 0), Word(record, 4), Word(record, 8));
        }

        return (Word(list, 4), faces);
    }

    /// <inheritdoc />
    private protected override (uint Removed, CasXboxPolyRemovalEntry[] Faces) FindHidden(
        string part, byte[] skin, Func<string, byte[]?> read) => ReadList(skin);

    private protected override (ParsedPs2Scene Layers, int Hidden) ReadSkin(
        byte[] file, CasXboxPolyRemovalEntry[] hidden, CancellationToken token) => XbxSkinLayers.Of(ThawSceneFile.Parse(file), hidden);

    private static uint Word(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
}
