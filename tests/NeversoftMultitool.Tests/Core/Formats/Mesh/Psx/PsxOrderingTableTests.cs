// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     The ordering-table rule of each build variant on the CPU: entries, slot selection and corner depth, and the
///     park preview's fixtures (PsxParkOrderingViewerTests) giving the same order through it.
/// </summary>
public sealed class PsxOrderingTableTests
{
    private static readonly PsxOrderingTable ThreeSlot = new(true, true, true);
    private static readonly PsxOrderingTable TwoSlot = new(false, true, true);
    private static readonly PsxOrderingTable Apocalypse = new(false, false, false);

    /// <summary>Entries are 4 raw units wide, the top entry takes everything from 0x3FFC, and the bias is added first.</summary>
    [Theory]
    [InlineData(0x3FFB, 0, 0xFFE)]
    [InlineData(0x3FFC, 0, 0xFFF)]
    [InlineData(0x7FFF, 0, 0xFFF)]
    [InlineData(0x80, -0x80, 0)]
    [InlineData(100, 0x80, 0x39)]
    [InlineData(0, 0, 0)]
    public void EntryIsTheBiasedDepthOverFour(int depth, int bias, int entry)
    {
        Assert.Equal(entry, ThreeSlot.Entry(depth, bias));
        Assert.Equal(entry, TwoSlot.Entry(depth, bias));
        Assert.Equal(entry, Apocalypse.Entry(depth, bias));
    }

    /// <summary>A negative biased depth goes to entry 0, except where the build skips the clamp (last entry).</summary>
    [Fact]
    public void NegativeDepthFollowsTheBuildsClamp()
    {
        Assert.Equal(0, ThreeSlot.Entry(-5, 0));
        Assert.Equal(0, TwoSlot.Entry(-5, 0));
        Assert.Equal(PsxOrderingTable.LastEntry, Apocalypse.Entry(-5, 0));
        Assert.Equal(PsxOrderingTable.LastEntry, Apocalypse.Entry(100, -0x80));
        Assert.Equal(PsxOrderingTable.LastEntry, Apocalypse.Entry(PsxOrderingTable.BackgroundDepth, 0));
    }

    /// <summary>Flags 0x6000 select slot A in a two-slot build and slot C in a three-slot build.</summary>
    /// <param name="flags">The face flags.</param>
    /// <param name="twoSlot">The <see cref="PsxOrderingSlot" /> of a two-slot build: 0 none, 1 A, 2 B, 3 C.</param>
    /// <param name="threeSlot">The slot of a three-slot build.</param>
    [Theory]
    [InlineData((ushort)0x0000, 0, 0)]
    [InlineData((ushort)0x2000, 1, 1)]
    [InlineData((ushort)0x4000, 2, 2)]
    [InlineData((ushort)0x6000, 1, 3)]
    [InlineData((ushort)0x6240, 1, 3)]
    public void SlotSelectionPerVariant(ushort flags, int twoSlot, int threeSlot)
    {
        Assert.Equal((PsxOrderingSlot)twoSlot, TwoSlot.Slot(flags));
        Assert.Equal((PsxOrderingSlot)twoSlot, Apocalypse.Slot(flags));
        Assert.Equal((PsxOrderingSlot)threeSlot, ThreeSlot.Slot(flags));
    }

    /// <summary>A corner's depth is truncated toward minus infinity and saturated to a signed halfword.</summary>
    [Theory]
    [InlineData(78.75, 78)]
    [InlineData(-0.5, -1)]
    [InlineData(40000.0, 0x7FFF)]
    [InlineData(-40000.0, -0x8000)]
    public void CornerDepthIsTheSaturatedIr3(double rawDepth, int depth) =>
        Assert.Equal(depth, PsxOrderingTable.Depth(rawDepth));

    /// <summary>
    ///     The park preview's "buckets" fixtures in a camera at the origin looking down -Z, through the CPU rule: entries
    ///     descending, then object and face ordinals descending, as the preview sorts them.
    /// </summary>
    [Fact]
    public void ParkPreviewFixturesKeepTheirOrder()
    {
        var wall = Face(Triangle(-35), 2, 5);
        var quarterPipe = Face([.. Triangle(-20), -80], 1, 1);
        var a = Face(Triangle(-20.1), 2, 0);
        var b = Face(Triangle(-21.0), 1, 1);
        var c = Face(Triangle(-20.1), 2, 3);
        var positive = Face(Triangle(-19), 1, 2, 12);
        var negative = Face(Triangle(-27), 1, 3, -24);
        var clipped0 = Face(Triangle(-8), 4, 6, -200);
        var clipped1 = Face(Triangle(-20), 6, 1, -800);
        var clippedFar0 = Face(Triangle(-9000), 0, 2);
        var clippedFar1 = Face(Triangle(-11000), 0, 1);
        var wideDepth = Face(Triangle(-40000 / 2.25), 1, 0, -24000);
        var upperEqual = Face(Triangle(-(2191 * 4 + 2) / 2.25), 3, 1);
        var upperNear = Face(Triangle(-(2190 * 4 + 2) / 2.25), 3, 1);
        var behind = Face(Triangle(40000 / 2.25), 1, 0, 40000);
        var lowerEqual = Face(Triangle(-(1808 * 4 + 2) / 2.25), 3, 1);
        var lowerNear = Face(Triangle(-(1807 * 4 + 2) / 2.25), 3, 1);

        AssertOrder([wall, quarterPipe], [quarterPipe, wall]); // The fourth corner is farthest.
        AssertOrder([a, b, c], [c, a, b]); // Both source ordinals sort in reverse in one entry.
        AssertOrder([a, negative, positive], [positive, a, negative]); // Bias is in raw units.
        AssertOrder([clipped0, clipped1], [clipped1, clipped0]);
        AssertOrder([clippedFar1, clippedFar0], [clippedFar0, clippedFar1]);
        Assert.Equal(2191, wideDepth.Entry); // Without IR3 saturation this would be 4000.
        AssertOrder([wideDepth, upperNear, upperEqual], [upperEqual, wideDepth, upperNear]);
        Assert.Equal(1808, behind.Entry);
        AssertOrder([behind, lowerNear, lowerEqual], [lowerEqual, behind, lowerNear]);
    }

    /// <summary>A triangle's corner depths (z along -Z, in document units) at one depth plane.</summary>
    private static double[] Triangle(double z) => [z, z, z];

    private static Fixture Face(double[] cornerZ, int objectIndex, int faceIndex, int bias = 0)
    {
        // THPS2 final: raw units are document units times 2.25, the camera looks down -Z.
        var depth = cornerZ.Max(z => PsxOrderingTable.Depth(-z * 2.25));
        return new Fixture(ThreeSlot.Entry(depth, bias), objectIndex, faceIndex);
    }

    private static void AssertOrder(Fixture[] input, Fixture[] expected)
    {
        var sorted = input.OrderByDescending(static face => face.Entry)
            .ThenByDescending(static face => face.ObjectIndex)
            .ThenByDescending(static face => face.FaceIndex)
            .ToArray();
        Assert.Equal(expected, sorted);
    }

    private sealed record Fixture(int Entry, int ObjectIndex, int FaceIndex);
}
