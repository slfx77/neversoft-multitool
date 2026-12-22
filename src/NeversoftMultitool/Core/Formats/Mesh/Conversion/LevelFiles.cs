// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The files of the game that a THPS4, Underground or Underground 2 level belongs to: on the PS2, on the Xbox, and on Windows,
///     where the files of Underground 2 have the names that they have on the Xbox.
/// </summary>
internal sealed class LevelFiles : IDisposable
{
    // THPS4 keeps its scripts in one folder. The Xbox game of Underground 2 has them in a package.
    private static readonly string[] ScriptFolders =
        ["scripts/", "scripts/game/", "scripts/game/misc/", "pre/qb_scripts/scripts/game/", "pre/qb_scripts/scripts/game/misc/"];

    private const string NetworkSuffix = "_net";
    private const string ScriptExtension = ".qb";
    private const string TextureExtension = ".tex";

    private static readonly Kind[] Kinds =
    [
        new(".geom.ps2", ".geom", ThugConsole.Ps2, static (scene, textures) =>
        {
            var model = Ps2GeomLayer.Read(scene, textures);
            return (document, prefix, token) => model.AppendTo(document, prefix, null, token);
        }),
        new(".scn.xbx", ".mdl", ThugConsole.Xbox, static (scene, textures) =>
            AppendScene(XbxSceneFile.Parse(scene), XbxTexFile.Parse(textures))),
        new(".scn.ngc", ".mdl", ThugConsole.GameCube, static (scene, textures) =>
            AppendScene(XbxSceneFile.Parse(scene), DisneyNgcTexFile.Parse(textures))),
        new(Thps4PcDatSceneFile.SceneSuffix, ".mdl", ThugConsole.Thps4Windows, static (scene, textures) =>
            AppendScene(Thps4PcDatSceneFile.Parse(scene), Thps4PcDatTextureFile.Parse(textures)))
    ];

    private readonly AssetSource _scene;
    private readonly Kind _kind;
    private readonly (GameFiles Files, string Folder)? _game;

    private LevelFiles(AssetSource scene, Kind kind)
    {
        _scene = scene;
        _kind = kind;
        var name = FileName(scene)[..^kind.Level.Length];
        IsNetworkLevel = name.EndsWith(NetworkSuffix, StringComparison.OrdinalIgnoreCase);
        Name = IsNetworkLevel ? name[..^NetworkSuffix.Length] : name;
        _game = GameFiles.OfLevel(scene);
    }

    /// <summary>Adds a model to a document. The names of all that it adds begin with the prefix.</summary>
    internal delegate void Append(ModelDocument document, string prefix, CancellationToken token);

    private delegate Append ReadModelFiles(byte[] scene, byte[] textures);

    /// <summary>The level's name, as its files have it.</summary>
    internal string Name { get; }

    /// <summary>Whether this is the level as network games load it.</summary>
    internal bool IsNetworkLevel { get; }

    /// <summary>Opens the files of a level's game.</summary>
    /// <param name="scene">The level's scene.</param>
    /// <returns>The files, or null when the scene does not have the name of such a level.</returns>
    internal static LevelFiles? Of(AssetSource scene) => KindOf(scene) is { } kind ? new LevelFiles(scene, kind) : null;

    /// <summary>How the game of a level names and stores its files, or null when the scene does not have the name of such a level.</summary>
    /// <param name="scene">The level's scene.</param>
    internal static ThugConsole? ConsoleOf(AssetSource scene) => KindOf(scene)?.Console;

    /// <inheritdoc />
    public void Dispose() => _game?.Files.Dispose();

    /// <summary>Reads the script with the level's nodes, or returns null when there is none.</summary>
    internal byte[]? ReadNodes()
    {
        return ReadLevelScript(Name + ScriptExtension);
    }

    /// <summary>Reads the scripts that those of the nodes call: the level's own and the game's. What is not there is left out.</summary>
    /// <param name="token">Cancels the reading.</param>
    internal List<Thps3ProQb> ReadSharedScripts(CancellationToken token)
    {
        var scripts = new List<Thps3ProQb>();
        var own = Name + "_scripts" + ScriptExtension;
        if (ReadLevelScript(own) is { } level)
        {
            scripts.Add(new Thps3ProQb(QbFile.Parse(level, own), token));
        }

        foreach (var name in LevelNodeScript.SharedScripts)
        {
            if (ScriptFolders.Select(folder => _game?.Files.Read(folder + name)).FirstOrDefault(static file => file is not null) is { } file)
            {
                scripts.Add(new Thps3ProQb(QbFile.Parse(file, name), token));
            }
        }

        return scripts;
    }

    /// <summary>Reads a model that the level's nodes name, or returns null when the game does not have it.</summary>
    /// <param name="path">The model's path below <c>models</c>, without an extension.</param>
    internal Append? ReadModel(string path) =>
        ReadModelFile(path + _kind.Model) is { } scene && ReadModelFile(path + TextureExtension) is { } textures
            ? _kind.Read(scene, textures)
            : null;

    // The Xbox game of Underground 2 has the scripts of a level in a package of their own.
    private byte[]? ReadLevelScript(string file) =>
        _scene.TryReadRelativeCompanion(file) ?? _game?.Files.Read($"{_game?.Folder}/{file}") ??
        _game?.Files.Read($"pre/{Name}_scripts/levels/{Name}/{file}");

    private static string FileName(AssetSource scene) => Path.GetFileName(scene.EntryName.Replace('\\', '/'));

    private static Kind? KindOf(AssetSource scene)
    {
        var file = FileName(scene);
        return Array.Find(Kinds, kind => file.EndsWith(kind.Level, StringComparison.OrdinalIgnoreCase) && file.Length > kind.Level.Length);
    }

    private byte[]? ReadModelFile(string path)
    {
        var file = "models/" + _kind.Console.NameOf(path);
        return _game?.Files.Read(file) ?? _game?.Files.Read($"pre/{Name}ped/{file}");
    }

    private static Append AppendScene(XbxScene.XbxScene scene, Ps2TexResult textures)
    {
        var pictures = textures.Textures.Where(static texture => texture.Pixels is not null).DistinctBy(static texture => texture.Checksum)
            .ToDictionary(static texture => texture.Checksum);
        var resolver = MeshCompanionResolver.CreateXbxTextureResolver(pictures);
        return (document, prefix, token) =>
        {
            token.ThrowIfCancellationRequested();
            XbxGeometryWriter.PopulateXbxScene(document, scene, resolver,
                materialStartIndex: MeshModelParser.AppendXbxMaterials(document, scene, prefix), namePrefix: prefix, textureNamePrefix: prefix);
        };
    }

    /// <summary>What the scene of a level is named on one console, what a model is, and how to read it.</summary>
    private sealed record Kind(string Level, string Model, ThugConsole Console, ReadModelFiles Read);
}
