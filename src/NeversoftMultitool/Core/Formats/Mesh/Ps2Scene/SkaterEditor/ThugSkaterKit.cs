// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Cas;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using NeversoftMultitool.Core.Formats.Texture;
using ParsedPs2Scene = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene.Ps2Scene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The skater editor of an unpacked PS2 copy of Underground or Underground 2.</summary>
internal sealed class ThugSkaterKit
{
    private const string NameScript = "scripts/game/misc/compress.qb";
    private const string AnyPart = "models/skater_male/skater_male.skin.ps2";
    private const string ClipName = "Idle";
    private const string FirstGraphic = "images/bits/cag_workspace";
    private const int GraphicSize = 128;

    private readonly ThugSkaterFiles _files;
    private readonly ThugSkaterScripts _scripts;
    private readonly Lazy<QbStructNameTables> _names;
    private readonly Lazy<CreatedGraphicPieces> _pieces;
    private readonly Ps2Skeleton _rig;
    private readonly SkaAnimation _clip;

    private ThugSkaterKit(string root, CancellationToken token)
    {
        _files = new ThugSkaterFiles(root);
        _scripts = ThugSkaterScripts.Read(_files.Find, token);
        _names = new Lazy<QbStructNameTables>(() => QbStructNameTables.TryRead(QbFile.Parse(_files.Require(NameScript)), token)
            ?? throw new InvalidDataException("The game's scripts hold no name tables."));
        _pieces = new Lazy<CreatedGraphicPieces>(() => CreatedGraphicPieces.Find(root, token)
            ?? throw new InvalidDataException("The game has no graphic editor."));
        var rig = _files.Require("skeletons/thps6_human.ske.ps2", "skeletons/thps5_human.ske.ps2");
        _rig = SkeletonAssetLoader.Parse(rig, File.ReadAllBytes(rig));
        var keys = SkaCompressTable.TryLoad(_files.Require("anims/standardkeyq.bin"), _files.Require("anims/standardkeyt.bin"));
        _clip = SkaFile.Parse(File.ReadAllBytes(_files.Require($"anims/thps6_skater_basics/{ClipName}.ska.ps2",
            $"anims/thps5_skater_basics/{ClipName}.ska.ps2")), keys);
        Skaters = FindSkaters();
    }

    /// <summary>A skater the game came with.</summary>
    /// <param name="Name">The name the game shows.</param>
    /// <param name="IsReadyMade">Whether the skater editor offers it as a start, and it is not one of the game's own skaters.</param>
    /// <param name="Appearance">What it is made of.</param>
    internal sealed record Skater(string Name, bool IsReadyMade, Thps3ProQb.Value Appearance);

    private sealed record LoadedPart(ThugSkaterRecipe.Part Part, ParsedPs2Scene Scene, CasPolyRemovalDocument? Hidden);

    /// <summary>The editor's ready-made skaters, then the game's own, then the secret ones.</summary>
    internal IReadOnlyList<Skater> Skaters { get; }

    /// <summary>Loads the editor of a game.</summary>
    /// <param name="path">The unpacked game, or the folder in it that holds its scripts.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The editor, or null when the folder holds none of this kind.</returns>
    internal static ThugSkaterKit? TryLoad(string path, CancellationToken token)
    {
        return FindRoot(path) is { } root ? new ThugSkaterKit(root, token) : null;
    }

    /// <summary>Reads only the scripts of a game's editor.</summary>
    /// <param name="path">The unpacked game, or the folder in it that holds its scripts.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The scripts, or null when the folder holds no editor of this kind.</returns>
    internal static ThugSkaterScripts? TryReadScripts(string path, CancellationToken token) =>
        FindRoot(path) is { } root ? ThugSkaterScripts.Read(new ThugSkaterFiles(root).Find, token) : null;

    /// <summary>What one of the game's skaters is made of.</summary>
    internal static ThugSkaterAppearance Read(Skater skater) => new(QbScriptStruct.Read(skater.Appearance));

    /// <summary>Reads the skater a save holds.</summary>
    /// <exception cref="InvalidDataException">The file is no save of this game, or holds no skater.</exception>
    internal ThugSkaterAppearance ReadSave(string path)
    {
        var data = NeversoftSaveFile.Read(File.ReadAllBytes(path), _names.Value).Data;
        return ThugSkaterAppearance.TryRead(data) ?? throw new InvalidDataException("The save holds no skater.");
    }

    /// <summary>Builds a skater into a model.</summary>
    /// <param name="appearance">What it is made of. The outfit rules change it.</param>
    /// <param name="name">The name of the model.</param>
    /// <param name="token">Cancels the work.</param>
    internal ThugSkaterModel Compose(ThugSkaterAppearance appearance, string name, CancellationToken token)
    {
        ThugSkaterRules.Apply(_scripts, appearance);
        if (_scripts.SpreadsHeadColour)
        {
            Thug2SkinColour.Apply(_scripts, appearance);
        }

        var recipe = ThugSkaterRecipe.Create(_scripts, appearance);
        var scale = new ThugSkaterScale(_scripts, appearance);
        var document = new ModelDocument { Name = name, SourceKind = ModelSourceKind.Ps2Scene, PreserveVertexNormals = true };
        var rig = Ps2SceneGeometryWriter.BuildPs2Skeleton(_rig, Matrix4x4.CreateScale(scale.Whole));
        document.Skeletons.Add(rig);
        var skin = new ThugSkaterSkin(document, recipe, scale.Apply(rig));

        var parts = recipe.Parts.Select(part => Load(part, token)).ToArray();
        var visibility = new Ps2OutfitVisibility([.. parts.Select(part => part.Hidden).OfType<CasPolyRemovalDocument>()]);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var graphic = new Lazy<Ps2Texture>(() => Graphic(appearance, token));
        var hidden = 0;
        foreach (var (part, scene, sidecar) in parts)
        {
            token.ThrowIfCancellationRequested();
            if (sidecar is not null)
            {
                hidden += visibility.Apply(scene, sidecar, token);
            }

            var textures = new ThugSkaterTextures(_files.Textures(part.Mesh));
            foreach (var picture in recipe.PicturesFor(part))
            {
                textures.Replace(picture.Old, () => Picture(picture.New));
            }

            foreach (var logo in recipe.LogosFor(part))
            {
                textures.Replace(logo.Old, () => Thug2CreatedLogo.Fit(graphic.Value, Picture(logo.Template), logo.Scale,
                    logo.IsTurned, logo.Board is null ? null : Picture(logo.Board)));
            }

            skin.Append(part, Unique(names, ModelDocumentGeometryAdapter.ResolveQbName(part.Slot, $"part_{part.Slot:X8}")), scene, textures);
        }

        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        if (document.TriangleCount == 0)
        {
            throw new InvalidDataException("The skater has no visible parts.");
        }

        SkaAnimationWriter.PopulateSkaAnimations(document, 0, [(ClipName, _clip)], preserveConstantChannels: true);
        return new ThugSkaterModel(document, recipe.Parts.Count, hidden);
    }

    private static string? FindRoot(string path) => !Directory.Exists(path)
        ? null
        : new[] { path }.Concat(Directory.EnumerateDirectories(path).Order(StringComparer.OrdinalIgnoreCase))
            .FirstOrDefault(folder => FileSystemAssetSource.FindRelativeFile(folder, ThugSkaterScripts.ListScript) is not null
                                      && new ThugSkaterFiles(folder).Find(AnyPart) is not null);

    private Ps2Texture Picture(string name) => ThugSkaterTextures.ReadPicture(_files.Picture(name));

    private Ps2Texture Graphic(ThugSkaterAppearance appearance, CancellationToken token)
    {
        // The game keeps the graphic in this picture, which shows a ready-made one until the player makes their own.
        var first = Picture(FirstGraphic);
        return appearance.Graphic is null
            ? first
            : first with
            {
                Width = GraphicSize,
                Height = GraphicSize,
                Pixels = CreatedGraphicPainter.Draw(appearance.Graphic, _pieces.Value, GraphicSize, token)
            };
    }

    private LoadedPart Load(ThugSkaterRecipe.Part part, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var scene = Ps2SceneFile.Parse(File.ReadAllBytes(_files.Skin(part.Mesh)));
        if (_files.Removal(part.Mesh) is not { } path)
        {
            return new LoadedPart(part, scene, null);
        }

        var hidden = CasPolyRemovalFile.Parse(File.ReadAllBytes(path), CasPolyRemovalPlatform.Ps2);
        return new LoadedPart(part, scene, _files.Compiled(part.Mesh) is { } compiled
            ? Thug2CompiledSkin.Renumber(hidden, File.ReadAllBytes(compiled), scene)
            : hidden);
    }

    private List<Skater> FindSkaters()
    {
        var skaters = new List<Skater>();
        foreach (var entry in _scripts.Require("custom_male_appearances").Elements())
        {
            Add(entry.Require("name").Text, true, entry.Require("struct").Key);
        }

        foreach (var entry in _scripts.Require("master_skater_list").Elements())
        {
            // One entry opens the list of the skaters a player can unlock.
            if (entry.Field("profile_list") is { } list)
            {
                foreach (var secret in _scripts.Global(list.Key)?.Elements() ?? [])
                {
                    Add(secret.Require("display_name").Text, false, secret.Require("ped_appearance_structure").Key);
                }
            }
            else
            {
                Add(entry.Require("display_name").Text, false, entry.Require("default_appearance").Key);
            }
        }

        return skaters;

        void Add(string name, bool isReadyMade, uint appearance)
        {
            // The entry for the player's own skater starts with the first ready-made one.
            if (_scripts.Global(appearance) is { Kind: QbTokenType.StartStruct } fields
                && !skaters.Exists(other => other.IsReadyMade && other.Appearance == fields))
            {
                skaters.Add(new Skater(name, isReadyMade, fields));
            }
        }
    }

    private static string Unique(HashSet<string> names, string name)
    {
        var unique = name;
        for (var number = 2; !names.Add(unique); number++)
        {
            unique = $"{name}_{number}";
        }

        return unique;
    }
}

/// <summary>A skater built into a model.</summary>
/// <param name="Document">The model.</param>
/// <param name="Parts">How many part files it uses.</param>
/// <param name="Hidden">How many faces other parts hide.</param>
internal sealed record ThugSkaterModel(ModelDocument Document, int Parts, int Hidden);
