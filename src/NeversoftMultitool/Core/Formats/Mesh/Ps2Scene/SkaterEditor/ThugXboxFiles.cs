// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Cas;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The files that people are made of in the Xbox and Windows games, which all have lists of hidden faces of one kind.</summary>
internal abstract class ThugXboxFiles : ThugConsole
{
    /// <inheritdoc />
    internal sealed override (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) ReadParts(
        IReadOnlyList<string> parts, Func<string, byte[]?> read, CancellationToken token)
    {
        var skins = new List<(byte[] File, uint Removed, CasXboxPolyRemovalEntry[] Faces)>(parts.Count);
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            var name = NameOf(part + ".skin");
            var file = read(name) ?? throw Missing(name);
            var (removed, faces) = FindHidden(part, file, read);
            skins.Add((file, removed, faces));
        }

        var worn = skins.Aggregate(0u, static (mask, skin) => mask | skin.Removed);
        var scenes = new List<ParsedPs2Scene>(parts.Count);
        var hidden = 0;
        foreach (var (file, _, faces) in skins)
        {
            token.ThrowIfCancellationRequested();
            var (scene, count) = ReadSkin(file, [.. faces.Where(face => (face.Mask & worn) != 0)], token);
            scenes.Add(scene);
            hidden += count;
        }

        return (scenes, hidden);
    }

    /// <summary>Finds what a part takes away from the whole outfit, and which of its own faces others can take away.</summary>
    /// <param name="part">The part's place without its extension.</param>
    /// <param name="skin">The part's skin.</param>
    /// <param name="read">Reads a file, or returns null when the game has none of that name.</param>
    private protected virtual (uint Removed, CasXboxPolyRemovalEntry[] Faces) FindHidden(
        string part, byte[] skin, Func<string, byte[]?> read)
    {
        if (read(NameOf(part + ".cas")) is not { } file)
        {
            return (0, []);
        }

        var list = ReadHidden(file);
        return (list.RemovalMask, [.. list.Entries.OfType<CasXboxPolyRemovalEntry>()]);
    }

    /// <summary>Reads the list of the faces that parts hide.</summary>
    /// <param name="file">The file.</param>
    private protected virtual CasPolyRemovalDocument ReadHidden(byte[] file) => CasPolyRemovalFile.Parse(file, CasPolyRemovalPlatform.Xbox);

    /// <summary>Reads a skin without the faces that the other parts hide.</summary>
    /// <param name="file">The file.</param>
    /// <param name="hidden">The faces.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The skin in layers, and how many of the faces it has.</returns>
    private protected abstract (ParsedPs2Scene Layers, int Hidden) ReadSkin(
        byte[] file, CasXboxPolyRemovalEntry[] hidden, CancellationToken token);
}
