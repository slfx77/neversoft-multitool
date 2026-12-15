// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>The park editor of an unpacked PS2 copy of Underground, Underground 2 or American Wasteland.</summary>
/// <remarks>The themes share the editor's pieces and their textures and differ in their surroundings and sky.</remarks>
internal sealed class ThugParkKit
{
    private const int MapVersion = 20004;

    private static readonly uint RailObject = QbChecksum.HashLower(ThugParkRails.RailObject);
    private static readonly uint PostObject = QbChecksum.HashLower(ThugParkRails.PostObject);

    private readonly ThugParkSource _source;
    private readonly NeversoftSaveScripts _scripts;
    private readonly ThugParkPieces _pieces;
    private readonly Dictionary<uint, ColObject> _collision;
    private readonly Ps2GeomLayer _editor;

    private ThugParkKit(ThugParkSource source, CancellationToken token)
    {
        _source = source;
        _scripts = new NeversoftSaveScripts(source.NamePath, QbStructNameTables.TryRead(QbFile.Parse(source.NamePath), token)
            ?? throw new InvalidDataException($"{source.NamePath} holds no name tables."), source.PiecePath);
        var pieces = source.ReadPieces();
        _pieces = ReadPieces(source, pieces.Scene, token);
        _collision = ColFile.Parse(source.ReadCollision()).Objects.ToDictionary(shape => shape.Checksum);
        _editor = pieces.ToLayer();
        Parks = source.FindParks();
    }

    /// <summary>The parks the game came with, in order.</summary>
    internal IReadOnlyList<(int Number, string Path)> Parks { get; }

    /// <summary>Loads the editor of a game.</summary>
    /// <param name="path">The unpacked game, or the folder in it that holds its data.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The editor, or null when the folder holds none of this kind.</returns>
    internal static ThugParkKit? TryLoad(string path, CancellationToken token) =>
        ThugParkSource.Find(path) is { } source ? new ThugParkKit(source, token) : null;

    /// <summary>Reads only what the pieces of a game's editor are made of.</summary>
    /// <param name="path">The unpacked game, or the folder in it that holds its data.</param>
    /// <param name="token">Cancels the reading.</param>
    /// <returns>The pieces, or null when the folder holds no editor of this kind.</returns>
    internal static ThugParkPieces? TryReadPieces(string path, CancellationToken token) =>
        ThugParkSource.Find(path) is { } source ? ReadPieces(source, source.ReadPieceScene(), token) : null;

    /// <summary>Reads a park from one of the game's park files or from a save.</summary>
    /// <exception cref="InvalidDataException">The file holds no park this editor can load.</exception>
    internal ThugPark Read(string path)
    {
        var file = File.ReadAllBytes(path);
        var park = NeversoftSaveHeader.TryRead(file) is null
            ? ThugPark.ReadFile(file, _scripts.Names)
            : ThugPark.TryRead(NeversoftSaveFile.Read(file, _scripts.Names).Data)
              ?? throw new InvalidDataException("The save holds no park.");
        return park.Map.Version == MapVersion
            ? park
            : throw new InvalidDataException($"The park has map version {park.Map.Version}, which this game does not load.");
    }

    /// <summary>Finds where every part of a park goes.</summary>
    internal ThugParkLayout Lay(ThugPark park) => ThugParkLayout.Build(park.Map, _scripts.Pieces, _pieces);

    /// <summary>Builds a park into a level.</summary>
    /// <param name="park">The park.</param>
    /// <param name="name">The name of the model.</param>
    /// <param name="token">Cancels the work.</param>
    internal ThugParkModel Compose(ThugPark park, string name, CancellationToken token)
    {
        var layout = Lay(park);
        var scene = new ThugParkScene(_editor.Scene);
        foreach (var part in layout.Parts)
        {
            token.ThrowIfCancellationRequested();
            scene.Add(part);
        }

        var (rails, posts) = AddRails(scene, park.Rails, new ThugParkGround(layout.Parts, _collision));
        var level = _editor with { Scene = scene.Build() };
        var document = ModelDocument.CreateNative(name, ModelSourceKind.Ps2Geom,
            new Ps2GeomNativeSource(level.Scene, level.Textures, level.Tex0));
        var theme = park.Map.Theme + 1;
        _source.ReadSky(theme).ToLayer().AppendTo(document, "sky__", new PsxSkyRenderMetadata(LayerIndex: 0), token);
        level.AppendTo(document, "level__", null, token);
        Surroundings(theme, park.Map).AppendTo(document, "shell__", null, token);
        return new ThugParkModel(document, layout, rails, posts);
    }

    private static ThugParkPieces ReadPieces(ThugParkSource source, byte[] scene, CancellationToken token) =>
        ThugParkPieces.Read(new Thps3ProQb(source.ReadPieceScript(), token), Ps2GeomObjectBoxes.Read(scene));

    private static (int Rails, int Posts) AddRails(ThugParkScene scene, IReadOnlyList<IReadOnlyList<ThugParkRailPoint>> rails,
        ThugParkGround ground)
    {
        if (rails.Count == 0)
        {
            return (0, 0);
        }

        var railModel = scene.Model(RailObject);
        var postModel = scene.Model(PostObject);
        if (!ThugParkRails.IsRailModel(railModel) || !ThugParkRails.IsPostModel(postModel))
        {
            throw new InvalidDataException("The editor's rail and post models do not have the corners its rail editor expects.");
        }

        var pieces = 0;
        var posts = 0;
        foreach (var rail in rails)
        {
            foreach (var piece in ThugParkRails.Rails(rail, railModel))
            {
                scene.Add(RailObject, piece);
                pieces++;
            }

            foreach (var post in ThugParkRails.Posts(rail, postModel, ground.HeightAt))
            {
                scene.Add(PostObject, post);
                posts++;
            }
        }

        return (pieces, posts);
    }

    // The game turns off everything of the surroundings that stands where the park is.
    // THUG source, Sk/ParkEditor2/EdMap.cpp, CParkManager::RebuildInnerShell.
    private Ps2GeomLayer Surroundings(int theme, ThugParkMap map)
    {
        var scenery = _source.ReadSurroundings(theme);
        var layer = scenery.ToLayer();
        var (left, right) = Middles(map.X, map.Width, map.FloorSide);
        var (near, far) = Middles(map.Z, map.Length, map.FloorSide);
        var covered = Ps2GeomObjectBoxes.Read(scenery.Scene)
            .Where(shape => shape.Value is var box
                            && box.Centre.X + box.HalfExtents.X >= left && box.Centre.X - box.HalfExtents.X <= right
                            && box.Centre.Z + box.HalfExtents.Z >= near && box.Centre.Z - box.HalfExtents.Z <= far)
            .Select(shape => shape.Key).ToHashSet();
        return layer with { Scene = new Ps2GeomScene { Leaves = [.. layer.Scene.Leaves.Where(leaf => !covered.Contains(leaf.SceneObject))] } };
    }

    // The middles of the first and the last cell of the park.
    private static (float First, float Last) Middles(int start, int cells, int side) =>
        ((start + 0.5f - side / 2) * ThugParkPieces.CellSize, (start + cells - 0.5f - side / 2) * ThugParkPieces.CellSize);
}
