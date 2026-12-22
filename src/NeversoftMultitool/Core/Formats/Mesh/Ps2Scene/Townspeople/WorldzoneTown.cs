// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>
///     Builds the people and animals of one American Wasteland, Project 8 or Proving Ground zone as they are when it begins.
/// </summary>
/// <remarks>
///     A node names a profile. The profile names a part in each of its lists, or lists from which the game draws one part at
///     random (<c>random_parts</c>), and the parameters of the logic that moves them. The zone's own lists, such as
///     <c>z_ho_ped_body</c>, are in its script <c>z_ho_peds.qb</c> and its parts in its package <c>z_hoped.pak</c>.
/// </remarks>
internal sealed class WorldzoneTown : IDisposable
{
    private const int Moments = 4;
    private static readonly uint Human = QbChecksum.HashLower("thps7_human");
    private static readonly uint DescId = QbChecksum.HashLower("desc_id");
    private static readonly uint RandomParts = QbChecksum.HashLower("random_parts");
    private static readonly uint NeverByChance = QbChecksum.HashLower("no_random");
    private static readonly uint Skater = QbChecksum.HashLower("pedmotion_skater");
    private static readonly uint[] Idles = [QbChecksum.HashLower("idle"), QbChecksum.HashLower("default")];

    // The game's own lists of parts and its rules for people.
    private static readonly string[] Scripts =
    [
        "scripts/game/cas_parts.qb", "scripts/game/scaling.qb", "scripts/cas_ped_m.qb", "scripts/cas_ped_f.qb", "scripts/profile_ped.qb",
        "scripts/game/ped/pedlogic_data.qb"
    ];

    private static readonly string[] SharedPackages =
        ["worlds/global/global.pak.ps2", "pak/perm_anims/perm_anims.pak.ps2", "pak/unloadable_anims/unloadable_anims.pak.ps2"];

    private readonly GameFiles _files;
    private readonly WorldzonePedFiles _source;
    private readonly ThugSkaterScripts _scripts;
    private readonly ThugSkaterBody _body;
    private readonly Dictionary<(uint Slot, uint Part), int> _drawn = [];

    // One object per skeleton and animation, so those who look and do the same share a model.
    private readonly Dictionary<uint, Ps2Skeleton?> _rigs = [];
    private readonly Dictionary<(uint Skeleton, uint Clip), SkaAnimation?> _clips = [];

    // The scripts that the nodes of the people start with, and those they call.
    private QbScriptSet Starts { get; init; } = new([]);

    private WorldzoneTown(GameFiles files, WorldzonePedFiles source, ThugSkaterScripts scripts)
    {
        _files = files;
        _source = source;
        _scripts = scripts;
        _body = new ThugSkaterBody(source);
    }

    /// <summary>Opens the people's files for a zone.</summary>
    /// <param name="zone">
    ///     The zone's package, at <c>worlds/worldzones/x/x.pak.ps2</c> below DATAP or in DATAP.WAD, or <c>x.pak.wpc</c> in the
    ///     Windows version.
    /// </param>
    /// <param name="package">The zone's package.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The town, or null when the zone is not in such a game or the game has no lists for people.</returns>
    internal static WorldzoneTown? TryOpen(AssetSource zone, WorldzonePedFiles.Package package, CancellationToken token)
    {
        // A zone's own lists of parts come first, then the game's.
        if (ZoneName(zone.EntryName) is not { } name || Read(package, $"worlds/worldzones/{name}/{name}_peds.qb") is not { } zoneScript ||
            Ps2WorldzoneInstall.FromZone(zone, token) is not { } install || Open(install, "pak/qb.pak.ps2", token) is not { } global)
        {
            return null;
        }

        // The packages to search for parts, skeletons and animations, the zone's own first.
        var packages = new List<WorldzonePedFiles.Package>();
        if (Open(install, $"worlds/worldzones/{name}/{name}ped.pak.ps2", token) is { } people)
        {
            packages.Add(people);
        }

        packages.Add(package);
        packages.AddRange(SharedPackages.Select(place => Open(install, place, token)).OfType<WorldzonePedFiles.Package>());
        var files = new List<Thps3ProQb>();
        foreach (var script in Scripts.Select(place => Read(global, place)).OfType<QbFile>().Prepend(zoneScript))
        {
            files.Add(new Thps3ProQb(script, token));
        }

        var starts = new[] { $"worlds/worldzones/{name}/{name}.qb", $"worlds/worldzones/{name}/{name}_scripts.qb" }
            .Select(place => Read(package, place))
            .Concat(LevelNodeScript.SharedScripts.Select(script =>
                Read(global, "scripts/game/" + script) ?? Read(global, "scripts/game/misc/" + script)))
            .OfType<QbFile>().Select(script => new Thps3ProQb(script, token));
        var game = install.OpenFiles();
        return new WorldzoneTown(game, new WorldzonePedFiles(game, packages, IsWindows(zone.EntryName)),
            new ThugSkaterScripts(files, ["ped_editable_list", name + "_editable_list"])) 
        {
            Starts = new QbScriptSet(starts)
        };
    }

    /// <inheritdoc />
    public void Dispose() => _files.Dispose();

    /// <summary>Which way someone faces: along their path when the script they start with takes them there, else as their node says.</summary>
    internal Quaternion Direction(Ps2WorldzonePeds.Ped person) =>
        person.Script != 0 && person.Next is { } next && LevelNodeScript.FacesNext(Starts, person.Script) &&
        LevelNodeScript.Toward(person.Position, next) is { } turn
            ? turn
            : person.Rotation;

    /// <summary>Works out what someone looks like and does, or returns null when the game lacks something of theirs.</summary>
    internal Town.Figure? Meet(Ps2WorldzonePeds.Ped person)
    {
        if (_scripts.Global(person.Profile) is not { Kind: QbTokenType.StartStruct } profile)
        {
            return null;
        }

        var lots = new TownLots(person.Name);
        var appearance = new ThugSkaterAppearance(QbScriptStruct.Read(profile));
        DrawParts(profile, appearance, lots);
        var recipe = ThugSkaterRecipe.Create(_scripts, appearance);
        var created = Struct(appearance.Fields.Value("creation_params"));
        var skeleton = person.Skeleton is not 0 ? person.Skeleton : created?.Value("SkeletonName") as uint? ?? Human;

        // A woman's skeleton plays the animations of the one it refers to.
        var moves = created?.Value("referencechecksum") as uint? ?? skeleton;
        if (recipe.Parts.Count == 0 || Rig(skeleton) is not { } rig || Clip(person, appearance, moves) is not { } clip)
        {
            return null;
        }

        var scale = new ThugSkaterScale(_scripts, appearance);
        var look = string.Join('|', recipe.Parts.Select(static part => part.Mesh)) + scale.Whole;
        return new Town.Figure(look, recipe, scale, rig, clip, (int)(lots.Draw() * Moments) / (float)Moments, Vector3.One);
    }

    /// <summary>Builds someone as a model without a skeleton.</summary>
    internal ModelDocument Build(Town.Figure figure, string name, CancellationToken token)
    {
        var model = _body.Build(figure.Recipe, figure.Rig, figure.Scale, name, NoGraphic, token).Document;
        StillPose.Take(model, figure.Clip, figure.Moment);
        return model;
    }

    /// <summary>The name of a zone, which <c>z_ho.pak.ps2</c> and <c>z_ho_net.pak.ps2</c> share, or null for another file.</summary>
    internal static string? ZoneName(string file)
    {
        const string Network = "_net";
        var name = Path.GetFileName(file);
        if (!name.EndsWith(".pak.ps2", StringComparison.OrdinalIgnoreCase) && !IsWindows(file))
        {
            return null;
        }

        name = name[..^".pak.xxx".Length];
        return name.EndsWith(Network, StringComparison.OrdinalIgnoreCase) ? name[..^Network.Length] : name;
    }

    private static bool IsWindows(string file) => file.EndsWith(".pak.wpc", StringComparison.OrdinalIgnoreCase);

    private static Lazy<Ps2Texture> NoGraphic => new(() => throw new InvalidDataException("A zone's person has no graphic of their own."));

    /// <summary>Reads a script from a package.</summary>
    internal static QbFile? Read(WorldzonePedFiles.Package package, string place) =>
        package.Read(place) is { } data ? QbFile.Parse(data, Path.GetFileName(place)) : null;

    /// <summary>Opens a package with its companion data file, <c>x.pab.ps2</c> beside <c>x.pak.ps2</c>.</summary>
    internal static WorldzonePedFiles.Package? Open(Ps2WorldzoneInstall install, string place, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (install.Find(place, token) is not { } package)
        {
            return null;
        }

        var companion = install.Find(place[..^".pak.ps2".Length] + ".pab.ps2", token);
        return WorldzonePedFiles.Package.Of(package.ReadBytes(), companion?.ReadBytes());
    }

    // Each list that the profile leaves to chance gets one of its parts. Nothing comes a second time before everything else
    // has come once.
    private void DrawParts(Thps3ProQb.Value profile, ThugSkaterAppearance appearance, TownLots lots)
    {
        var random = profile.Fields().FirstOrDefault(field => field.Key.Key == RandomParts).Data;
        if (random is not { Kind: QbTokenType.StartArray } lists)
        {
            return;
        }

        foreach (var list in lists.Elements().Where(static list => list.Kind == QbTokenType.StartArray))
        {
            if (list.Elements().Where(static item => item.Kind == QbTokenType.Name).Select(static item => (uint?)item.Key)
                    .FirstOrDefault() is not { } slot)
            {
                continue;
            }

            var options = _scripts.Options(slot).Where(static option => !option.Fields.Flags.Contains(NeverByChance)).ToList();
            if (options.Count == 0)
            {
                continue;
            }

            var least = options.Min(option => _drawn.GetValueOrDefault((slot, option.Name("desc_id") ?? 0)));
            var fresh = options.FindAll(option => _drawn.GetValueOrDefault((slot, option.Name("desc_id") ?? 0)) == least);
            var drawn = fresh[(int)(lots.Draw() * fresh.Count)];
            var part = drawn.Name("desc_id") ?? 0;
            _drawn[(slot, part)] = least + 1;
            var choice = new QbScriptParameters();
            choice.Set(DescId, part);
            appearance.Set(slot, choice);
        }
    }

    // What they do when the zone begins: the node's or the profile's animation, else the first standing one of their logic.
    private SkaAnimation? Clip(Ps2WorldzonePeds.Ped person, ThugSkaterAppearance appearance, uint skeleton)
    {
        var logic = Struct(appearance.Fields.Value("pedlogic_params"));
        var assets = Struct(logic?.Value("anim_assets"));
        if (assets is null && logic?.Value("navigation_mode") as uint? == Skater)
        {
            assets = Struct(QbChecksum.HashLower("default_M_skater_anim_assets"));
        }
        else if (assets is null && skeleton == Human)
        {
            assets = Struct(QbChecksum.HashLower("default_M_anim_assets"));
        }

        var named = new[] { person.Clip, appearance.Fields.Value("defaultanimname") as uint? ?? 0 }
            .Concat(new[] { "stand", "idle" }.Select(kind => First(assets?.Value(kind))))
            .Where(static clip => clip != 0).Concat(Idles);
        return named.Select(clip => ReadClip(skeleton, clip)).FirstOrDefault(static clip => clip is not null);
    }

    private Ps2Skeleton? Rig(uint name)
    {
        if (!_rigs.TryGetValue(name, out var rig))
        {
            _rigs[name] = rig = _source.ReadSkeleton(name);
        }

        return rig;
    }

    private SkaAnimation? ReadClip(uint skeleton, uint clip)
    {
        if (!_clips.TryGetValue((skeleton, clip), out var found))
        {
            _clips[(skeleton, clip)] = found = _source.ReadClip(skeleton, clip);
        }

        return found;
    }

    private QbScriptParameters? Struct(object? name) =>
        name is uint key && _scripts.Global(key) is { Kind: QbTokenType.StartStruct } found ? _scripts.Fields(found) : null;

    private static uint First(object? value) => value switch
    {
        uint name => name,
        List<QbStructBuffer.Component> list => list.Select(static item => item.Value).OfType<uint>().FirstOrDefault(),
        _ => 0
    };
}
