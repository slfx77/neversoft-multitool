// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The files that people are made of in the PS2 games.</summary>
internal sealed class ThugPs2Files : ThugConsole
{
    /// <inheritdoc />
    internal override string NameOf(string file) => file + ".ps2";

    // A layer's picture can be wholly transparent on purpose.
    /// <inheritdoc />
    internal override Ps2TexResult ReadTextures(byte[] file) => Ps2TextureParser.Parse(file, fixAllZeroAlpha: false);

    /// <inheritdoc />
    internal override Ps2TexResult ReadPicture(byte[] file) => ReadTextures(file);

    /// <inheritdoc />
    internal override SkaAnimation ReadClip(byte[] file, SkaCompressTable? table) => SkaFile.Parse(file, table);

    /// <inheritdoc />
    internal override (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) ReadParts(
        IReadOnlyList<string> parts, Func<string, byte[]?> read, CancellationToken token)
    {
        var scenes = new List<(ParsedPs2Scene Scene, CasPolyRemovalDocument? Sidecar)>(parts.Count);
        foreach (var part in parts)
        {
            token.ThrowIfCancellationRequested();
            scenes.Add(ReadPart(part, read));
        }

        var visibility = new Ps2OutfitVisibility([.. scenes.Select(part => part.Sidecar).OfType<CasPolyRemovalDocument>()]);
        var hidden = 0;
        foreach (var (scene, sidecar) in scenes)
        {
            hidden += sidecar is null ? 0 : visibility.Apply(scene, sidecar, token);
        }

        return ([.. scenes.Select(part => part.Scene)], hidden);
    }

    private static (ParsedPs2Scene Scene, CasPolyRemovalDocument? Sidecar) ReadPart(string part, Func<string, byte[]?> read)
    {
        // Underground 2 keeps the model that can still be edited beside the one it draws.
        var editable = read(part + ".iskin.ps2");
        var drawn = read(part + ".skin.ps2");
        var scene = Ps2SceneFile.Parse(editable ?? drawn ?? throw Missing(part + ".skin.ps2"));
        if (read(part + ".cas.ps2") is not { } sidecar)
        {
            return (scene, null);
        }

        var hidden = CasPolyRemovalFile.Parse(sidecar, CasPolyRemovalPlatform.Ps2);
        return (scene, editable is null || drawn is null ? hidden : Thug2CompiledSkin.Renumber(hidden, drawn, scene));
    }
}
