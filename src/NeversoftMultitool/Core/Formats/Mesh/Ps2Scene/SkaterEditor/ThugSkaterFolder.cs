// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Qb;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The skater editor of Underground and Underground 2, whose files an unpacked copy holds one by one.</summary>
/// <param name="root">The folder that holds the game's data.</param>
internal sealed class ThugSkaterFolder(string root) : ThugSkaterSource(root)
{
    private const string ListScript = "scripts/game/cas_parts.qb";
    private const string AnyPart = "models/skater_male/skater_male.skin.ps2";

    private static readonly string[] Packages =
        ["", "pre/skaterparts/", "pre/casfiles/", "pre/skeletons/", "pre/anims/", "pre/unloadableanims/", "pre/netanims/", "pre/bits/"];

    // Underground 2 has no deck layers.
    private static readonly string[] Scripts =
    [
        ListScript, "scripts/game/cas_skater_m.qb", "scripts/game/cas_skater_f.qb", "scripts/game/cas_skater_shared.qb",
        "scripts/game/decks.qb", "scripts/game/deck_layers.qb", "scripts/game/cas_logos.qb", "scripts/game/scaling.qb",
        "scripts/game/skater/iniskater_exceptions.qb", "scripts/game/skater/skater_profile.qb", "scripts/game/casutils.qb",
        "scripts/cas_ped_m.qb", "scripts/cas_ped_f.qb", "scripts/profile_ped.qb", "levels/mainmenu/mainmenu_scripts.qb"
    ];

    /// <inheritdoc />
    internal override string FirstGraphic => "images/bits/cag_workspace";

    /// <summary>Opens the editor in a folder, or returns null when the folder has none of this kind.</summary>
    internal static ThugSkaterFolder? TryOpen(string folder)
    {
        var source = new ThugSkaterFolder(folder);
        return FileSystemAssetSource.FindRelativeFile(folder, ListScript) is not null && source.Find(folder, AnyPart) is not null
            ? source
            : null;
    }

    /// <inheritdoc />
    internal override ThugSkaterScripts ReadScripts(CancellationToken token) =>
        ThugSkaterScripts.Read(Scripts.Select(script => Find(Root, script)).OfType<string>().Select(path => QbFile.Parse(path)), token);

    /// <inheritdoc />
    internal override QbFile ReadNameScript() => QbFile.Parse(Require("scripts/game/misc/compress.qb"));

    /// <inheritdoc />
    internal override Ps2Skeleton ReadRig()
    {
        var path = Require("skeletons/thps6_human.ske.ps2", "skeletons/thps5_human.ske.ps2");
        return SkeletonAssetLoader.Parse(path, File.ReadAllBytes(path));
    }

    /// <inheritdoc />
    internal override SkaAnimation ReadIdle() => SkaFile.Parse(
        File.ReadAllBytes(Require("anims/thps6_skater_basics/Idle.ska.ps2", "anims/thps5_skater_basics/Idle.ska.ps2")),
        SkaCompressTable.TryLoad(Require("anims/standardkeyq.bin"), Require("anims/standardkeyt.bin")));

    /// <inheritdoc />
    internal override (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) ReadParts(IReadOnlyList<string> meshes, CancellationToken token)
    {
        var parts = new List<(ParsedPs2Scene Scene, CasPolyRemovalDocument? Sidecar)>(meshes.Count);
        foreach (var mesh in meshes)
        {
            token.ThrowIfCancellationRequested();
            parts.Add(ReadPart(Stem(mesh)));
        }

        var visibility = new Ps2OutfitVisibility([.. parts.Select(part => part.Sidecar).OfType<CasPolyRemovalDocument>()]);
        var hidden = 0;
        foreach (var (scene, sidecar) in parts)
        {
            hidden += sidecar is null ? 0 : visibility.Apply(scene, sidecar, token);
        }

        return ([.. parts.Select(part => part.Scene)], hidden);
    }

    /// <inheritdoc />
    internal override uint? FindTexture(string name, Func<uint, bool> contains) => Thps4ShopTextureLookup.FindSource(name, contains);

    /// <inheritdoc />
    protected override string? Find(string folder, string place) =>
        Packages.Select(package => base.Find(folder, package + place)).FirstOrDefault(path => path is not null);

    private (ParsedPs2Scene Scene, CasPolyRemovalDocument? Sidecar) ReadPart(string stem)
    {
        // Underground 2 keeps the model that can still be edited beside the one it draws.
        var editable = Find(Root, stem + ".iskin.ps2");
        var drawn = Find(Root, stem + ".skin.ps2");
        var scene = Ps2SceneFile.Parse(File.ReadAllBytes(editable ?? drawn ?? Require(stem + ".skin.ps2")));
        if (Find(Root, stem + ".cas.ps2") is not { } sidecar)
        {
            return (scene, null);
        }

        var hidden = CasPolyRemovalFile.Parse(File.ReadAllBytes(sidecar), CasPolyRemovalPlatform.Ps2);
        return (scene, editable is null || drawn is null ? hidden : Thug2CompiledSkin.Renumber(hidden, File.ReadAllBytes(drawn), scene));
    }
}
