// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using NeversoftMultitool.Core.Formats.Qb;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The skater editor of American Wasteland, whose scripts, skeleton and movements are in packages.</summary>
/// <remarks>
///     The parts and pictures lie beside the packages. A part is already compiled: it draws by itself, names its own joints and
///     carries the list of the faces that clothes hide. The packages of the other languages (<c>cas_ps2_f</c> and so on) hold
///     the same lists.
/// </remarks>
/// <param name="root">The folder that holds the game's data.</param>
internal sealed class ThugSkaterPackage(string root) : ThugSkaterSource(root)
{
    private const string Extension = ".ps2";
    private const string ScriptPackage = "pak/qb.pak.ps2";
    private const string ListPackage = "pak/cas/cas_ps2.pak.ps2";
    private const string MenuPackage = "worlds/worldzones/z_mainmenu/z_mainmenu.pak.ps2";
    private const string MovementPackage = "pak/perm_anims/perm_anims.pak.ps2";

    private static readonly string[] Scripts =
    [
        "scripts/game/cas_parts.qb", "scripts/game/scaling.qb", "scripts/game/skater/iniskater_exceptions.qb",
        "scripts/game/skater/skater_profile.qb", "scripts/game/casutils.qb", "scripts/cas_ped_m.qb", "scripts/cas_ped_f.qb",
        "scripts/profile_ped.qb", "scripts/game/menu/mainmenu_strings.qb", "scripts/game/level_strings.qb"
    ];

    // The game calls a movement by the sum of the checksums of the skeleton's name and its own.
    private static readonly uint Idle = unchecked(QbChecksum.HashLower(ThawPackagedRig.HumanName) + QbChecksum.HashLower("idle"));

    /// <inheritdoc />
    internal override string FirstGraphic => "images/cagr/cag_workspace";

    /// <summary>Opens the editor in a folder, or returns null when the folder has none of this kind.</summary>
    internal static ThugSkaterPackage? TryOpen(string folder) =>
        FileSystemAssetSource.FindRelativeFile(folder, ListPackage) is null ? null : new ThugSkaterPackage(folder);

    /// <inheritdoc />
    internal override ThugSkaterScripts ReadScripts(CancellationToken token)
    {
        var files = new List<QbFile>();
        using (var archive = Open(ScriptPackage))
        {
            files.AddRange(Scripts.Select(script => Read(archive, script)));
        }

        files.Add(ReadOnly(ListPackage, "cas_ps2_scripts.qb"));
        // This one lists the skaters a player can unlock.
        files.Add(ReadOnly(MenuPackage, "z_mainmenu_scripts.qb"));
        return ThugSkaterScripts.Read(files, token);
    }

    /// <inheritdoc />
    internal override QbFile ReadNameScript()
    {
        using var archive = Open(ScriptPackage);
        return Read(archive, "scripts/game/misc/compress.qb");
    }

    /// <inheritdoc />
    internal override Ps2Skeleton ReadRig() => ThawPackagedRig.TryLoadHuman(Root)
        ?? throw new InvalidDataException("The game has no skeleton for people.");

    /// <inheritdoc />
    internal override SkaAnimation ReadIdle()
    {
        using var archive = Open(MovementPackage);
        var entry = archive.Entries.FirstOrDefault(entry => entry.PakAssetChecksum == Idle)
                    ?? throw new InvalidDataException("The game has no movement for a skater who stands still.");
        return SkaFile.Parse(archive.ReadEntry(entry),
            SkaCompressTable.TryLoad(Require("anims/standardkeyq.bin"), Require("anims/standardkeyt.bin")));
    }

    /// <inheritdoc />
    internal override (IReadOnlyList<ParsedPs2Scene> Parts, int Hidden) ReadParts(IReadOnlyList<string> meshes, CancellationToken token)
    {
        var files = new List<byte[]>(meshes.Count);
        uint removed = 0;
        foreach (var mesh in meshes)
        {
            token.ThrowIfCancellationRequested();
            var file = File.ReadAllBytes(Require(Stem(mesh) + ".skin.ps2"));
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
            parts.Add(ThawPs2SkinFile.Parse(file, Find(Root, TexturePlace(mesh)) is { } textures ? File.ReadAllBytes(textures) : null));
        }

        return (parts, hidden);
    }

    /// <inheritdoc />
    internal override uint? FindTexture(string name, Func<uint, bool> contains)
    {
        // The checksum is that of the source picture's name, or of the one the converter made from it.
        var stem = name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return new[] { stem + ".png", stem + "_auto32m0.png" }.Select(static spelling => QbChecksum.HashLower(spelling)).Where(contains)
            .Select(static checksum => (uint?)checksum).FirstOrDefault();
    }

    private QbFile ReadOnly(string package, string script)
    {
        using var archive = Open(package);
        var entry = archive.FindByName(script + Extension) ?? archive.FindByName(script) ?? throw Missing(package, script);
        return QbFile.Parse(archive.ReadEntry(entry), script);
    }

    private static QbFile Read(IArchiveFileSystem archive, string script)
    {
        var entry = archive.FindByPath(script + Extension) ?? archive.FindByPath(script) ?? throw Missing(archive.DisplayPath, script);
        return QbFile.Parse(archive.ReadEntry(entry), script);
    }

    private IArchiveFileSystem Open(string package)
    {
        var path = Require(package);
        return ArchiveFileSystem.TryOpen(path) ?? throw new InvalidDataException($"{path} is not a package.");
    }

    private static InvalidDataException Missing(string package, string script) => new($"{package} holds no {script}.");
}
