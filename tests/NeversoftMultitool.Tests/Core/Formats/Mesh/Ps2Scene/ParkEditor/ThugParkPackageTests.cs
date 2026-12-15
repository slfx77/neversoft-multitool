// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;
using NeversoftMultitool.Core.Formats.Saves;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>American Wasteland's park editor, which is inside a package.</summary>
public sealed class ThugParkPackageTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)";

    /// <summary>The names of these pieces tell their size: 10 feet are a cell on the ground, and 4 feet are a floor step.</summary>
    [Theory]
    [InlineData("sk3ed_s_10x10x4", 0, 1, 1, 1)]
    [InlineData("sk3ed_s_10x20x8", 0, 1, 2, 2)]
    [InlineData("sk3ed_s_10x20x8", 1, 2, 2, 1)]
    [InlineData("sk3ed_so2_20x20x8", 0, 2, 2, 2)]
    public void APieceIsAsLargeAsItsNameSays(string piece, int rotation, int width, int height, int length)
    {
        var pieces = ThugParkKit.TryReadPieces(Game(), TestContext.Current.CancellationToken);

        Assert.NotNull(pieces);
        Assert.Equal((width, height, length), pieces.Extent(QbChecksum.HashLower(piece), rotation));
    }

    /// <summary>The numbers of a ready-made park select pieces the editor has, and none of the list's dead entries.</summary>
    [Fact]
    public void EveryReadyMadeParkIsMadeOfKnownPieces()
    {
        var game = Game();
        var scripts = Assert.Single(NeversoftSaveScripts.Find(game, TestContext.Current.CancellationToken));
        var pieces = ThugParkKit.TryReadPieces(game, TestContext.Current.CancellationToken)!;
        var dead = QbChecksum.HashLower("sk6ed_dead");

        var used = Directory.EnumerateFiles(Path.Combine(game, "customparks"), "custom*.prk")
            .SelectMany(file => ThugPark.ReadFile(File.ReadAllBytes(file), scripts.Names).Map.Pieces)
            .Select(piece => scripts.PieceName(piece.Index)).ToArray();

        Assert.Equal((506, 98), (scripts.Pieces.Count, scripts.Pieces.Count(name => name == dead)));
        Assert.Equal(1412, used.Length);
        Assert.DoesNotContain(dead, used.OfType<uint>());
        Assert.All(used, name => Assert.NotNull(pieces.Extent(name!.Value, 0)));
    }

    private string Game()
    {
        var game = Path.Combine(paths.SampleBuildsDir ?? "", paths.ResolveBuildName(Build), "DATAP");
        Assert.SkipUnless(Directory.Exists(game), $"{Build} is unavailable.");
        return game;
    }
}
