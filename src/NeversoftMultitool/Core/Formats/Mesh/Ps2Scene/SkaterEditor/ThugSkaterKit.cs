// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using NeversoftMultitool.Core.Formats.Texture;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>The skater editor of an unpacked PS2 copy of Underground, Underground 2 or American Wasteland.</summary>
internal sealed class ThugSkaterKit
{
    private const string ClipName = "Idle";
    private const int GraphicSize = 128;

    private static readonly uint Board = QbChecksum.HashLower("board");
    private static readonly uint OwnBoard = QbChecksum.HashLower("ped_board");
    private static readonly uint UnlockedSkater = QbChecksum.HashLower("ped_skater");
    private static readonly uint UnlockedSkaters = QbChecksum.HashLower("ped_profile_list");

    private readonly ThugSkaterSource _source;
    private readonly ThugSkaterScripts _scripts;
    private readonly Lazy<QbStructNameTables> _names;
    private readonly Lazy<CreatedGraphicPieces> _pieces;
    private readonly Ps2Skeleton _rig;
    private readonly SkaAnimation _clip;

    private ThugSkaterKit(ThugSkaterSource source, CancellationToken token)
    {
        _source = source;
        _scripts = source.ReadScripts(token);
        _names = new Lazy<QbStructNameTables>(() => QbStructNameTables.TryRead(source.ReadNameScript(), token)
            ?? throw new InvalidDataException("The game's scripts hold no name tables."));
        _pieces = new Lazy<CreatedGraphicPieces>(() => CreatedGraphicPieces.Find(source.Root, token)
            ?? throw new InvalidDataException("The game has no graphic editor."));
        _rig = source.ReadRig();
        _clip = source.ReadIdle();
        Skaters = FindSkaters();
    }

    /// <summary>A skater the game came with.</summary>
    /// <param name="Name">The name the game shows.</param>
    /// <param name="IsReadyMade">Whether the skater editor offers it as a start, and it is not one of the game's own skaters.</param>
    /// <param name="IsUnlocked">Whether it is a townsperson, or another secret skater, that a player can unlock.</param>
    /// <param name="Appearance">What it is made of.</param>
    internal sealed record Skater(string Name, bool IsReadyMade, bool IsUnlocked, Thps3ProQb.Value Appearance);

    /// <summary>The editor's ready-made skaters, then the game's own, then the secret ones.</summary>
    internal IReadOnlyList<Skater> Skaters { get; }

    /// <summary>Loads the editor of a game.</summary>
    /// <param name="path">The unpacked game, or the folder in it that holds its scripts.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The editor, or null when the folder holds none of this kind.</returns>
    internal static ThugSkaterKit? TryLoad(string path, CancellationToken token) =>
        ThugSkaterSource.Find(path) is { } source ? new ThugSkaterKit(source, token) : null;

    /// <summary>Reads only the scripts of a game's editor.</summary>
    /// <param name="path">The unpacked game, or the folder in it that holds its scripts.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The scripts, or null when the folder holds no editor of this kind.</returns>
    internal static ThugSkaterScripts? TryReadScripts(string path, CancellationToken token) =>
        ThugSkaterSource.Find(path)?.ReadScripts(token);

    /// <summary>What one of the game's skaters is made of.</summary>
    internal static ThugSkaterAppearance Read(Skater skater)
    {
        var appearance = new ThugSkaterAppearance(QbScriptStruct.Read(skater.Appearance));
        if (skater.IsUnlocked)
        {
            // The script PedFocus gives them the player's board when they are chosen, and in Underground takes away the one some
            // carry as townspeople. The later games leave that one, a simpler copy in the same place, under the new one.
            var board = new QbScriptParameters();
            board.Set("desc_id", QbChecksum.HashLower("default"));
            appearance.Set(Board, board);
            appearance.Clear(OwnBoard);
        }

        return appearance;
    }

    /// <summary>Reads the skaters a save holds.</summary>
    /// <exception cref="InvalidDataException">The file is no save of this game, or holds no skater.</exception>
    internal IReadOnlyList<ThugSavedSkater> ReadSave(string path)
    {
        var skaters = ThugSavedSkater.Read(NeversoftSaveFile.Read(File.ReadAllBytes(path), _names.Value).Data);
        return skaters.Count > 0 ? skaters : throw new InvalidDataException("The save holds no skater.");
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

        var (parts, hidden) = _source.ReadParts([.. recipe.Parts.Select(part => part.Mesh)], token);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var graphic = new Lazy<Ps2Texture>(() => Graphic(appearance, token));
        foreach (var (part, scene) in recipe.Parts.Zip(parts))
        {
            token.ThrowIfCancellationRequested();
            var textures = new ThugSkaterTextures(_source, part.Mesh);
            foreach (var picture in recipe.PicturesFor(part))
            {
                textures.Replace(picture.Old, () => _source.ReadPicture(picture.New));
            }

            foreach (var logo in recipe.LogosFor(part))
            {
                textures.Replace(logo.Old, () => Thug2CreatedLogo.Fit(graphic.Value, _source.ReadPicture(logo.Template), logo.Scale,
                    logo.IsTurned, logo.Board is null ? null : _source.ReadPicture(logo.Board)));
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

    private Ps2Texture Graphic(ThugSkaterAppearance appearance, CancellationToken token)
    {
        // The game keeps the graphic in this picture, which shows a ready-made one until the player makes their own.
        var first = _source.ReadPicture(_source.FirstGraphic);
        return appearance.Graphic is null
            ? first
            : first with
            {
                Width = GraphicSize,
                Height = GraphicSize,
                Pixels = CreatedGraphicPainter.Draw(appearance.Graphic, _pieces.Value, GraphicSize, token)
            };
    }

    private List<Skater> FindSkaters()
    {
        var skaters = new List<Skater>();
        foreach (var entry in _scripts.Require("custom_male_appearances").Elements())
        {
            Add(entry.Require("name").Text, true, false, entry.Require("struct").Key);
        }

        foreach (var entry in _scripts.Require("master_skater_list").Elements())
        {
            // One entry stands for the skaters a player can unlock. American Wasteland leaves out which list that is.
            if (entry.Field("profile_list") is not null || entry.Field("name")?.Key == UnlockedSkater)
            {
                foreach (var secret in _scripts.Global(entry.Field("profile_list")?.Key ?? UnlockedSkaters)?.Elements() ?? [])
                {
                    Add(Title(secret), false, true, secret.Require("ped_appearance_structure").Key);
                }
            }
            else
            {
                Add(Title(entry), false, false, entry.Require("default_appearance").Key);
            }
        }

        return skaters;

        string Title(Thps3ProQb.Value entry)
        {
            // American Wasteland keeps some names apart, as texts of their own.
            var name = entry.Require("display_name");
            return name.Kind == QbTokenType.Name ? _scripts.Global(name.Key)?.Text ?? name.Name : name.Text;
        }

        void Add(string name, bool isReadyMade, bool isUnlocked, uint appearance)
        {
            // The entry for the player's own skater starts with the first ready-made one.
            if (_scripts.Global(appearance) is { Kind: QbTokenType.StartStruct } fields
                && !skaters.Exists(other => other.IsReadyMade && other.Appearance == fields))
            {
                skaters.Add(new Skater(name, isReadyMade, isUnlocked, fields));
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
