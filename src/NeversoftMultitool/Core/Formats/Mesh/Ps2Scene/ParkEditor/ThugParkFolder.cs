// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>The park editor of Underground and Underground 2, whose files stand in folders.</summary>
/// <remarks>Underground keeps its textures and collision in <c>Pre</c> packages, Underground 2 beside the scenes.</remarks>
/// <param name="root">The folder that holds the game's data.</param>
internal sealed class ThugParkFolder(string root) : ThugParkSource(root)
{
    private const string Editor = "sk5ed";
    private const string PieceScript = "scripts/game/edpieces2.qb";
    private const string NameScript = "scripts/game/misc/compress.qb";

    /// <inheritdoc />
    internal override string NamePath => Require(NameScript);

    /// <inheritdoc />
    internal override string PiecePath => Require(PieceScript);

    /// <summary>Opens the editor in a folder, or returns null when the folder has none of this kind.</summary>
    internal static ThugParkFolder? TryOpen(string folder) =>
        FindFile(folder, ScenePath(Editor)) is not null && FindFile(folder, PieceScript) is not null ? new ThugParkFolder(folder) : null;

    /// <inheritdoc />
    internal override QbFile ReadPieceScript() => QbFile.Parse(PiecePath);

    /// <inheritdoc />
    internal override byte[] ReadPieceScene() => File.ReadAllBytes(Require(ScenePath(Editor)));

    /// <inheritdoc />
    internal override ThugParkScenery ReadPieces() => Read(Editor, Editor);

    /// <inheritdoc />
    internal override byte[] ReadCollision() => File.ReadAllBytes(
        Require($"levels/{Editor}/{Editor}.col.ps2", $"pre/{Editor}col/levels/{Editor}/{Editor}.col.ps2"));

    /// <inheritdoc />
    internal override ThugParkScenery ReadSky(int theme) => Read($"{Level(theme)}_sky", Level(theme));

    /// <inheritdoc />
    internal override ThugParkScenery ReadSurroundings(int theme) => Read($"{Level(theme)}_shell", Level(theme));

    private static string Level(int theme) => theme == 1 ? Editor : Editor + theme.ToString(CultureInfo.InvariantCulture);

    private static string ScenePath(string name) => $"levels/{name}/{name}.geom.ps2";

    private ThugParkScenery Read(string name, string level) => new(File.ReadAllBytes(Require(ScenePath(name))),
        File.ReadAllBytes(Require($"levels/{name}/{name}.tex.ps2", $"pre/{level}scn/levels/{name}/{name}.tex.ps2")), false);
}
