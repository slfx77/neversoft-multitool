// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Texture;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>How one console's games name and store the files that people are made of.</summary>
internal abstract class ThugConsole
{
    /// <summary>The PS2.</summary>
    internal static ThugConsole Ps2 { get; } = new ThugPs2Files();

    /// <summary>The Xbox, and Underground 2 on Windows.</summary>
    internal static ThugConsole Xbox { get; } = new ThugXbxFiles();

    /// <summary>THPS4 on Windows.</summary>
    internal static ThugConsole Thps4Windows { get; } = new Thps4DatFiles();

    /// <summary>Disney's Extreme Skate Adventure on the GameCube.</summary>
    internal static ThugConsole GameCube { get; } = new DisneyNgcFiles();

    /// <summary>American Wasteland on Windows.</summary>
    internal static ThugConsole ThawWindows { get; } = new ThawWpcFiles();

    /// <summary>The name that the console gives a file.</summary>
    /// <param name="file">The file, as the scripts spell it: <c>x.skin</c>, <c>x.ska</c>.</param>
    internal abstract string NameOf(string file);

    /// <summary>Reads the pictures of a part.</summary>
    internal abstract Ps2TexResult ReadTextures(byte[] file);

    /// <summary>Reads a file with one picture.</summary>
    internal abstract Ps2TexResult ReadPicture(byte[] file);

    /// <summary>Reads an animation.</summary>
    /// <param name="file">The file.</param>
    /// <param name="table">The table that the game's animations are packed with.</param>
    internal abstract SkaAnimation ReadClip(byte[] file, SkaCompressTable? table);

    /// <summary>Reads the models of an outfit, without the faces that its parts hide on each other.</summary>
    /// <param name="parts">The parts' places without extensions.</param>
    /// <param name="read">Reads a file, or returns null when the game has none of that name.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The models in the same order, and the number of faces that are hidden.</returns>
    /// <exception cref="InvalidDataException">The game does not have one of the parts.</exception>
    internal abstract (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) ReadParts(
        IReadOnlyList<string> parts, Func<string, byte[]?> read, CancellationToken token);

    /// <summary>What is thrown when the game does not have a file.</summary>
    protected static InvalidDataException Missing(string place) => new($"The game has no {place}.");
}
