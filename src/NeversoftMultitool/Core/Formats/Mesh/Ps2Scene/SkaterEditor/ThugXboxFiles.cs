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
        var sidecars = new List<CasPolyRemovalDocument?>(parts.Count);
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            sidecars.Add(read(NameOf(part + ".cas")) is { } file ? ReadHidden(file) : null);
        }

        var worn = sidecars.Aggregate(0u, static (mask, sidecar) => mask | (sidecar?.RemovalMask ?? 0));
        var scenes = new List<ParsedPs2Scene>(parts.Count);
        var hidden = 0;
        foreach (var (part, sidecar) in parts.Zip(sidecars))
        {
            token.ThrowIfCancellationRequested();
            var name = NameOf(part + ".skin");
            var faces = sidecar?.Entries.OfType<CasXboxPolyRemovalEntry>().Where(face => (face.Mask & worn) != 0).ToArray() ?? [];
            var (scene, count) = ReadSkin(read(name) ?? throw Missing(name), faces, token);
            scenes.Add(scene);
            hidden += count;
        }

        return (scenes, hidden);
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
