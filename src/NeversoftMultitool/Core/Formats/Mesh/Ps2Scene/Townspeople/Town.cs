// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>Builds the people and animals of one THPS4, Underground or Underground 2 level as they are when the level begins.</summary>
internal sealed class Town : IDisposable
{
    private const string ScriptExtension = ".qb";
    private const string ScriptFolder = "scripts";
    private const string ProfileScript = "/profile_ped.qb";
    private const string ModelFolder = "models/";

    // Animals of one kind that do the same share a model when they are in the same part of it.
    private const int Moments = 4;
    private static readonly uint Default = QbChecksum.HashLower("default");
    private static readonly HashSet<uint> Women = [QbChecksum.HashLower("ped_f"), QbChecksum.HashLower("ped_female")];
    private static readonly Dictionary<uint, uint> UsualClips = new()
    {
        [QbChecksum.HashLower("thps5_human")] = QbChecksum.HashLower("WStandIdle1"),
        [QbChecksum.HashLower("thps6_human")] = QbChecksum.HashLower("WStandIdle1"),
        [QbChecksum.HashLower("ped_female")] = QbChecksum.HashLower("Ped_F_Idle1")
    };

    private readonly GameFiles _files;
    private readonly QbScriptSet _scripts;
    private readonly ThugSkaterScripts _parts;
    private readonly ThugSkaterBody _body;
    private readonly TownClips _clips;
    private readonly TownWardrobe _wardrobe;
    private readonly Func<uint, bool> _isThere;

    private Town(GameFiles files, ThugConsole console, IReadOnlyList<Thps3ProQb> scripts, string level, Func<uint, bool> isThere)
    {
        // The people's parts and animations are in the packages that the game loads for every level and in those of this one.
        var source = new ThugSkaterFolder(files, console, $"pre/{level}/", $"pre/{level}_scripts/", $"pre/{level}ped/");
        _files = files;
        _scripts = new QbScriptSet(scripts);
        _parts = new ThugSkaterScripts(scripts);
        _body = new ThugSkaterBody(source);
        _clips = new TownClips(_scripts, source);
        _wardrobe = new TownWardrobe(_parts, QbChecksum.HashLower("load_" + level));
        _isThere = isThere;
    }

    /// <summary>What someone looks like and what they do.</summary>
    /// <param name="Look">What tells them from others: the file with the whole body, or an object of their own.</param>
    /// <param name="Recipe">What the body is put together from.</param>
    /// <param name="Scale">The size that belongs to the parts, or null.</param>
    /// <param name="Rig">The skeleton.</param>
    /// <param name="Clip">What they do.</param>
    /// <param name="Moment">When, as a share of the animation's length.</param>
    /// <param name="Size">How much larger a script makes them.</param>
    internal sealed record Figure(
        object Look, ThugSkaterRecipe Recipe, ThugSkaterScale? Scale, Ps2Skeleton Rig, SkaAnimation Clip, float Moment, Vector3 Size);

    /// <summary>Opens the files of the game that a level belongs to.</summary>
    /// <param name="scene">The level's scene in the game, such as <c>levels/x/x.geom.ps2</c>.</param>
    /// <param name="isThere">Whether something of a name is in the level from the start.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The town, or null when the level's folder is not in such a game.</returns>
    internal static Town? TryOpen(AssetSource scene, Func<uint, bool> isThere, CancellationToken token)
    {
        if (LevelFiles.ConsoleOf(scene) is not { } console || GameFiles.OfLevel(scene) is not var (files, folder))
        {
            return null;
        }

        // The Xbox game has its scripts in packages, those of a level in one of its own.
        var level = Path.GetFileName(folder);
        var common = FindScripts(files, ScriptFolder, $"pre/qb_scripts/{ScriptFolder}");
        if (!common.Any(static place => place.EndsWith(ProfileScript, StringComparison.OrdinalIgnoreCase)))
        {
            files.Dispose();
            return null;
        }

        var scripts = new List<Thps3ProQb>();
        foreach (var place in FindScripts(files, folder, $"pre/{level}_scripts/levels/{level}").Concat(common))
        {
            token.ThrowIfCancellationRequested();
            scripts.Add(new Thps3ProQb(QbFile.Parse(files.Read(place)!, Path.GetFileName(place)), token));
        }

        return new Town(files, console, scripts, level, isThere);
    }

    /// <inheritdoc />
    public void Dispose() => _files.Dispose();

    /// <summary>Works out what someone looks like and does, or returns null when they are not to be seen.</summary>
    internal Figure? Meet(LevelPerson person)
    {
        var lots = new TownLots(person.Key);
        var outfit = person.Profile is { } profile && _scripts.Global(profile) is { Kind: QbTokenType.StartStruct } parts
            ? _wardrobe.Dress(parts, lots.Draw)
            : null;
        var opening = person.Script is { } script
            ? ActorScript.Follow(_scripts, script, person.Skeleton is { } kind && Women.Contains(kind), lots, _isThere)
            : null;
        if ((outfit is null && person.Skin is null) || opening is { IsThere: false } || person.Skeleton is not { } skeleton ||
            _clips.Skeleton(skeleton, person.Clips) is not { } rig)
        {
            return null;
        }

        // Some levels are left over from the game before. Their own game has no animations or no parts for the people in them.
        var (clip, hidden) = Choose(person, opening?.Moments ?? [], lots);
        var recipe = outfit is null ? ThugSkaterRecipe.OfOneFile(ModelFolder + person.Skin) : ThugSkaterRecipe.Create(_parts, outfit, hidden);
        if (clip is null || recipe.Parts.Count == 0)
        {
            return null;
        }

        // The script's size takes the place of the one that the profile has.
        var scale = outfit is null ? null : new ThugSkaterScale(_parts, outfit);
        var size = ThugSkaterScale.Of(opening?.Size) is { } given ? given / (scale?.Whole ?? Vector3.One) : Vector3.One;
        return new Figure((object?)person.Skin ?? recipe, recipe, scale, rig, clip, (int)(lots.Draw() * Moments) / (float)Moments, size);
    }

    /// <summary>Builds someone as a model without a skeleton.</summary>
    /// <param name="figure">What they look like and do.</param>
    /// <param name="name">The name of the model.</param>
    /// <param name="token">Cancels the work.</param>
    internal ModelDocument Build(Figure figure, string name, CancellationToken token)
    {
        var model = _body.Build(figure.Recipe, figure.Rig, figure.Scale, name, NoGraphic, token).Document;
        StillPose.Take(model, figure.Clip, figure.Moment);
        return model;
    }

    private static IReadOnlyList<string> FindScripts(GameFiles files, string folder, string packed) =>
        files.Below(folder, ScriptExtension) is { Count: > 0 } places ? places : files.Below(packed, ScriptExtension);

    private static Lazy<Ps2Texture> NoGraphic => new(() => throw new InvalidDataException("A townsperson has no graphic of their own."));

    // Of the animations that the script starts with, the one that it plays most.
    private (SkaAnimation? Clip, IReadOnlyList<uint> Hidden) Choose(
        LevelPerson person, IReadOnlyList<ActorScript.Moment> moments, TownLots lots)
    {
        var plays = moments.GroupBy(static moment => moment.Clip).OrderByDescending(static play => play.Count())
            .ThenBy(_ => lots.Draw()).Select(static play => play.Last());
        foreach (var moment in plays)
        {
            if (_clips.Clip(person.Clips, moment.Clip) is { } clip)
            {
                return (clip, moment.Hidden);
            }
        }

        var usual = person.DefaultClip ?? (person.Skeleton is { } skeleton && UsualClips.TryGetValue(skeleton, out var known) ? known : Default);
        return (_clips.Clip(person.Clips, usual) ?? _clips.Clip(person.Clips, Default), []);
    }
}
