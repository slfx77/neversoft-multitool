// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.ParkEditor;
using NeversoftMultitool.Tests.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Ps2Scene.ParkEditor;

/// <summary>The space the park editor's pieces take.</summary>
public sealed class ThugParkPiecesTests
{
    /// <summary>A piece of two objects covers both, and a quarter turn swaps its sides.</summary>
    [Theory]
    [InlineData("ramp", 0, 2, 1, 3)]
    [InlineData("ramp", 1, 3, 1, 2)]
    [InlineData("pair", 0, 3, 4, 3)]
    [InlineData("pair", 1, 3, 4, 3)]
    [InlineData("long", 0, 4, 1, 3)]
    [InlineData("long", 3, 3, 1, 4)]
    public void AnExtent(string piece, int rotation, int width, int height, int length)
    {
        var script = QbSource.Read(
            """
            Ed_standard_metapieces = [
            { multiple = [ { ramp [ 0 0 0 ] } { post [ 2 1 0 ] } ] name = pair }
            { multiple = [ { ramp [ 0 0 0 ] } { ramp [ 2 0 0 ] } ] name = long }
            ]
            """);
        var pieces = ThugParkPieces.Read(script, new Dictionary<uint, Ps2GeomObjectBox>
        {
            [Key("ramp")] = Box(2, 1, 3),
            [Key("post")] = Box(1, 3, 1)
        });

        Assert.Equal((width, height, length), pieces.Extent(Key(piece), rotation));
    }

    [Fact]
    public void APieceTheEditorDoesNotHave()
    {
        var pieces = ThugParkPieces.Read(QbSource.Read("Ed_standard_metapieces = [ ]"), new Dictionary<uint, Ps2GeomObjectBox>());

        Assert.Null(pieces.Extent(Key("gone"), 0));
    }

    private static uint Key(string name) => QbChecksum.HashLower(name);

    private static Ps2GeomObjectBox Box(int width, int height, int length) => new(Vector3.Zero,
        new Vector3(width * ThugParkPieces.CellSize, height * ThugParkPieces.StepHeight, length * ThugParkPieces.CellSize) / 2);
}
