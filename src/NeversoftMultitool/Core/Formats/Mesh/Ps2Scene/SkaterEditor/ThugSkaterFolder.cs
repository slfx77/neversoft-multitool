// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Qb;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The skater editor of Underground and Underground 2, whose files have places of their own in the game's data.</summary>
/// <param name="files">The game's files.</param>
/// <param name="console">How the console names and stores them.</param>
/// <param name="packages">The folders of packages, besides those that hold the editor's own files.</param>
internal sealed class ThugSkaterFolder(GameFiles files, ThugConsole console, params IEnumerable<string> packages)
    : ThugSkaterSource(files, console)
{
    private const string ListScript = "scripts/game/cas_parts.qb";
    private const string AnyPart = "models/skater_male/skater_male.skin";

    private readonly GameFiles _files = files;
    private readonly ThugConsole _console = console;

    private readonly string[] _packages =
        ["", "pre/skaterparts/", "pre/casfiles/", "pre/skeletons/", "pre/anims/", "pre/unloadableanims/", "pre/netanims/", "pre/bits/", .. packages];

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

    /// <summary>Opens the editor of a game, or returns null when the game has none of this kind.</summary>
    internal static ThugSkaterFolder? TryOpen(GameFiles files)
    {
        var source = new ThugSkaterFolder(files, ThugConsole.Ps2);
        return files.Has(ListScript) && source.Read(ThugConsole.Ps2.NameOf(AnyPart)) is not null ? source : null;
    }

    /// <inheritdoc />
    internal override ThugSkaterScripts ReadScripts(CancellationToken token) =>
        ThugSkaterScripts.Read(Scripts.Select(Read).OfType<byte[]>().Select(static script => QbFile.Parse(script)), token);

    /// <inheritdoc />
    internal override QbFile ReadNameScript() => QbFile.Parse(Require("scripts/game/misc/compress.qb"));

    /// <inheritdoc />
    internal override Ps2Skeleton ReadRig() => ReadSkeleton("skeletons/thps6_human.ske") ?? ReadSkeleton("skeletons/thps5_human.ske")
        ?? throw new InvalidDataException("The game has no skeleton for people.");

    /// <inheritdoc />
    internal override SkaAnimation ReadIdle() =>
        ReadClip("anims/thps6_skater_basics/Idle.ska") ?? ReadClip("anims/thps5_skater_basics/Idle.ska")
        ?? throw new InvalidDataException("The game has no movement for a skater who stands still.");

    /// <inheritdoc />
    internal override (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) ReadParts(IReadOnlyList<string> meshes, CancellationToken token) =>
        _console.ReadParts([.. meshes.Select(Stem)], Read, token);

    /// <inheritdoc />
    internal override uint? FindTexture(string name, Func<uint, bool> contains) => Thps4ShopTextureLookup.FindSource(name, contains);

    /// <inheritdoc />
    internal override byte[]? Read(string place) =>
        _packages.Select(package => _files.Read(package + place)).FirstOrDefault(static file => file is not null);
}
