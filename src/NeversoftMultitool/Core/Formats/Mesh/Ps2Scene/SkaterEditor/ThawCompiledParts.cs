// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Reads the compiled parts that American Wasteland, Project 8 and Proving Ground build people from.</summary>
internal static class ThawCompiledParts
{
    private const string SkinExtension = ".skin";

    /// <summary>Reads the parts of one outfit, without the faces that its parts hide on each other.</summary>
    /// <param name="meshes">The parts, as the scripts spell them: <c>models/x/y.skin</c>.</param>
    /// <param name="read">Reads a file of the game by its place, such as <c>models/x/y.skin.ps2</c>, or returns null.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The models in the same order, and the number of faces that are hidden.</returns>
    /// <exception cref="InvalidDataException">A part is missing or is not a compiled skin.</exception>
    internal static (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) Read(
        IReadOnlyList<string> meshes, Func<string, byte[]?> read, CancellationToken token)
    {
        var files = new List<byte[]>(meshes.Count);
        uint removed = 0;
        foreach (var mesh in meshes)
        {
            token.ThrowIfCancellationRequested();
            var file = read(Stem(mesh) + ".skin.ps2") ?? throw new InvalidDataException($"The game has no {mesh}.");
            if (!ThawPs2SkinFile.IsThawPs2Skin(file))
            {
                throw new InvalidDataException($"The part '{mesh}' is not a compiled skin.");
            }

            files.Add(file);
            removed |= ThawSkinHiding.RemovedBy(file);
        }

        var parts = new List<ParsedPs2Scene>(meshes.Count);
        var hidden = 0;
        foreach (var (file, mesh) in files.Zip(meshes))
        {
            token.ThrowIfCancellationRequested();
            hidden += ThawSkinHiding.Hide(file, removed);
            parts.Add(ThawPs2SkinFile.Parse(file, read(Stem(mesh) + ".tex.ps2")));
        }

        return (parts, hidden);
    }

    private static string Stem(string mesh) => mesh.EndsWith(SkinExtension, StringComparison.OrdinalIgnoreCase)
        ? mesh[..^SkinExtension.Length]
        : throw new InvalidDataException($"The part '{mesh}' is not a skin.");
}
