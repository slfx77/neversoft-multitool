// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneSectorTintTests
{
    private const uint Sector = 0xCAFE, LeafName = 0xBEEF, Above = 0x80224466, Below = 0x80DDCCBB;
    private static readonly Ps2WorldzoneLevelTint Day = new(0x80778899, 7, 9);
    private static readonly Dictionary<uint, uint> Outdoor = new() { [Sector] = 7 };

    [Fact]
    public void ChildColoursReplaceTheSectorWhileSiblingsResumeItsColour()
    {
        var nodes = Tree();
        var coloured = nodes[Offset(4)];
        var sibling = nodes[Offset(5)];
        Assert.Equal(LeafName, coloured.Checksum);
        Assert.Equal(0x80123456u, coloured.Colour);
        Assert.Equal(Sector, coloured.SectorColour?.Sector);
        Assert.Equal(Below, Resolve(coloured, Day));
        Assert.Equal(Day.Colour, Resolve(sibling, Day));
        // A=128 with neutral RGB disables the sector-colour flag and exposes the intervening ancestor.
        Assert.Equal(Above, Resolve(sibling, Day with { Colour = 0x80808080 }));
        Assert.Equal(Ps2WorldzoneLevelTint.ResetColour, Ps2WorldzoneSectorTint.Resolve(
            Draw(sibling), Day, new Dictionary<uint, uint> { [Sector] = 9 }));
        Assert.Null(Ps2WorldzoneSectorTint.Resolve(Draw(sibling), Day, new Dictionary<uint, uint> { [LeafName] = 7 }));
        Assert.Null(Ps2WorldzoneSectorTint.Resolve(Draw(sibling), Day, new Dictionary<uint, uint> { [Sector] = 11 }));
    }

    [Theory]
    [InlineData(58, false)]
    [InlineData(60, true)]
    [InlineData(62, true)]
    [InlineData(70, false)]
    [InlineData(72, true)]
    [InlineData(80, false)]
    [InlineData(82, false)]
    [InlineData(84, false)]
    [InlineData(null, false)]
    public void OnlyConfirmedPrelitTexturedDispatchesUseTheOrdinaryRgbKernel(int? dispatch, bool usesTint)
    {
        var source = Tree()[Offset(5)];
        var draw = Draw(source, dispatch);
        Assert.Equal(Sector, draw.SectorChecksum);
        var colour = Ps2WorldzoneSectorTint.Resolve(draw, Day, Outdoor);
        Assert.Equal(usesTint ? Day.Colour : (uint?)null, colour);
    }

    [Fact]
    public void InstancesAlternateLodsAndAmbiguousOwnersDoNotReceiveTheStaticColour()
    {
        var instance = Tree(childFlags: 0x1011);
        Assert.Equal(LeafName, instance[Offset(4)].Checksum);
        Assert.Null(instance[Offset(4)].SectorColour);
        Assert.Equal(0u, Draw(instance[Offset(4)]).ActivationChecksum);
        Assert.Equal(Sector, Draw(instance[Offset(5)]).ActivationChecksum);
        Assert.Equal(LeafName, new Ps2GeomLeaf { Vertices = [], Checksum = LeafName }.ActivationChecksum);
        Assert.Equal(Day.Colour, Resolve(instance[Offset(5)], Day));
        var lod = Tree(lod: 6);
        Assert.Null(lod[Offset(4)].SectorColour);
        Assert.Null(lod[Offset(6)].SectorColour);
        var duplicate = Tree(siblingOwner: Sector);
        Assert.Null(duplicate[Offset(4)].SectorColour);
        Assert.Null(duplicate[Offset(7)].SectorColour);
        Assert.Empty(Tree(lod: 2)); // A second path reaches the owning node itself.
    }

    private static uint? Resolve(Ps2GeomSectorColour.Leaf source, Ps2WorldzoneLevelTint preset) =>
        Ps2WorldzoneSectorTint.Resolve(Draw(source), preset, Outdoor);

    private static Ps2GeomLeaf Draw(Ps2GeomSectorColour.Leaf source, int? dispatch = 60) => new()
    {
        Vertices = [],
        Checksum = source.Checksum,
        LevelNode = source,
        SourceGsContext = new Ps2GeomGsContext { DrawDispatch = dispatch }
    };

    private static int Offset(int index) => 16 + 80 * index;

    private static Dictionary<int, Ps2GeomSectorColour.Leaf> Tree(uint childFlags = 0x11, int lod = -1,
        uint siblingOwner = 0x1234)
    {
        var bytes = new byte[Offset(8)];
        Write(0, (uint)Offset(0));
        Node(0, 1, child: 1); // Root receives the active majority colour.
        Node(1, 0x11, child: 2, colour: Above);
        Node(2, 0x15, child: 3, sibling: 7, checksum: Sector, colour: 0x81010203);
        Node(3, childFlags, child: 4, sibling: 5, colour: Below, nextLod: lod);
        Node(4, 3, checksum: LeafName, colour: 0x80123456);
        Node(5, 3, checksum: 0x5555);
        Node(6, 3, checksum: LeafName);
        Node(7, 7, checksum: siblingOwner);
        return Ps2GeomSectorColour.ReadTree(bytes, 0);

        void Node(int index, uint flags, int child = -1, int sibling = -1, uint checksum = 0, uint colour = 0, int nextLod = -1)
        {
            var start = Offset(index);
            Write(start + 0x1C, flags);
            Write(start + 0x20, Link(child));
            Write(start + 0x28, Link(sibling));
            Write(start + 0x30, checksum);
            Write(start + 0x3C, colour);
            Write(start + 0x4C, Link(nextLod));
        }

        static uint Link(int index) => index < 0 ? uint.MaxValue : (uint)Offset(index);
        void Write(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);
    }
}
