// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads the ordering-table facts from hand-assembled ProcessPolys selections and slot fills, then from the shipped
///     executable of every PlayStation build on hand.
/// </summary>
public sealed class PsxOrderingTableReaderTests(TestPaths paths)
{
    private const int HeaderSize = 0x800;
    private const uint LoadAddress = 0x80010000;
    private const uint Nop = 0;
    private const uint LhT1 = 0x86E90000;
    private const uint LwT1 = 0x8EE90000;

    /// <summary>The THPS1 final form: two slots read with <c>lh</c>, the negative clamp, item bytes.</summary>
    [Fact]
    public void ReadsATwoSlotBuildWithClampAndItemBytes()
    {
        var code = Concat(TwoSlot(LhT1, 0x2B4, 0x2C4, clamps: true), ItemFill(0x18, 0x2B4), ItemFill(0x1A, 0x2C4));

        Assert.Equal(new PsxOrderingTable(false, true, true), Read(code));
    }

    /// <summary>The Spider-Man final form: three slots, the clamp, item bytes for each slot including +0x19.</summary>
    [Fact]
    public void ReadsAThreeSlotBuild()
    {
        var code = Concat(ThreeSlot(), ThreeSlot(), ItemFill(0x18, 0x2B4), ItemFill(0x1A, 0x2C4),
            ItemFill(0x19, 0x344));

        Assert.Equal(new PsxOrderingTable(true, true, true), Read(code));
    }

    /// <summary>The Apocalypse form: <c>lw</c> slots, no negative clamp, slots copied from gp globals alone.</summary>
    [Fact]
    public void ReadsTheApocalypseForm()
    {
        var code = Concat(TwoSlot(LwT1, 0x204, 0x214, clamps: false), GlobalCopies(0x204, 0x214));

        Assert.Equal(new PsxOrderingTable(false, false, false), Read(code));
    }

    /// <summary>
    ///     Selections that disagree, a missing selection, item fills for some slots only, and a slot store from
    ///     something other than a global give no facts.
    /// </summary>
    [Fact]
    public void AnythingUnmatchedIsNotRead()
    {
        Assert.Null(Read(Concat(TwoSlot(LhT1, 0x2B4, 0x2C4, clamps: true), TwoSlot(LhT1, 0x2B4, 0x2C4, clamps: false),
            ItemFill(0x18, 0x2B4), ItemFill(0x1A, 0x2C4))));
        Assert.Null(Read(Concat(ItemFill(0x18, 0x2B4), ItemFill(0x1A, 0x2C4))));
        Assert.Null(Read(Concat(ThreeSlot(), ItemFill(0x18, 0x2B4), ItemFill(0x1A, 0x2C4))));
        Assert.Null(Read(Concat(TwoSlot(LwT1, 0x204, 0x214, clamps: false), GlobalCopies(0x204, 0x214),
            [0x3C011F80, 0xAC220204])));

        // A selection whose skip does not land where the biased path rejoins is not one.
        var broken = TwoSlot(LhT1, 0x2B4, 0x2C4, clamps: true);
        broken[1] = 0x13200008;
        Assert.Null(Read(Concat(broken, ItemFill(0x18, 0x2B4), ItemFill(0x1A, 0x2C4))));
        Assert.Null(PsxOrderingTableReader.Read(Encoding.ASCII.GetBytes("MZ"), out var reason));
        Assert.NotEmpty(reason);
    }

    /// <summary>
    ///     Every PlayStation build on hand: Apocalypse and the THPS1 prototype skip the clamp and use the globals alone;
    ///     two slots up to Spider-Man 2000-4-29 and the THPS2 prototypes and demo, three from Spider-Man 2000-6-12,
    ///     THPS2 final and on. The 2000-2-4 disc's launcher has no ProcessPolys.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="executable">The executable's file name in that build.</param>
    /// <param name="read">Whether facts are read.</param>
    /// <param name="thirdSlot">Whether flags 0x6000 select a third slot.</param>
    /// <param name="clamps">Whether a negative depth goes to entry 0.</param>
    /// <param name="itemBytes">Whether item bytes fill the slots.</param>
    [CorpusTheory]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73", true, false, false, false)]
    [InlineData("Spider-Man (1999-12-15, PSX - Prototype)", "PSX.EXE", true, false, true, true)]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "SCED_026.36", false, false, false, false)]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "HARNESS.EXE", true, false, true, true)]
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", "PSX.EXE", true, false, true, true)]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", "PSX.EXE", true, true, true, true)]
    [InlineData("Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75", true, true, true, true)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)", "SLUS_013.78", true, true, true, true)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "SLES_036.23", true, true, true, true)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", "SLUS_013.78", true, true, true, true)]
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "PSX.EXE", true, false, false, false)]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", true, false, true, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "SLUS_900.86", true, false, true, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE", true, false, true, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-6-2, PSX - Prototype)", "SLUS_900.86", true, false, true, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", true, true, true, true)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", true, true, true, true)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", true, true, true, true)]
    public void ShippedExecutablesGiveTheirBuildsOrdering(string build, string executable, bool read, bool thirdSlot,
        bool clamps, bool itemBytes)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} {executable} is not available.");
        var bytes = File.ReadAllBytes(path);

        var table = PsxOrderingTableReader.Read(bytes, out var reason);

        Assert.Equal(read ? new PsxOrderingTable(thirdSlot, clamps, itemBytes) : null, table);
        Assert.Equal(read, reason.Length == 0);
        Assert.Equal(table, PsxEngineProfile.Read(bytes).OrderingTable);
    }

    /// <summary>
    ///     <c>andi t9,t8,0x6000; beqz t9; andi t9,t8,0x2000; bnez t9,+2; load t1,A(s7); load t1,B(s7); nop;
    ///     addu t6,t6,t1</c>, the optional clamp, then the entry clamp (THPS2 SLUS_900.86 0x80099F80).
    /// </summary>
    private static uint[] TwoSlot(uint load, ushort first, ushort second, bool clamps) =>
    [
        0x33196000, clamps ? 0x13200009u : 0x13200006u, 0x33192000, 0x17200002, load | first, load | second, Nop,
        0x01C97021, .. clamps ? NegativeClamp : Array.Empty<uint>(), .. EntryClamp
    ];

    /// <summary>The three-slot selection of Spider-Man final 0x8007CB1C with its clamps.</summary>
    private static uint[] ThreeSlot() =>
    [
        0x33196000, 0x1320000C, 0x33192000, 0x13200005, LhT1 | 0x2C4, 0x33194000, 0x13200002, LhT1 | 0x2B4,
        LhT1 | 0x344, Nop, 0x01C97021, .. NegativeClamp, .. EntryClamp
    ];

    /// <summary><c>bgez t6,+2; nop; addu t6,zero,zero</c>.</summary>
    private static uint[] NegativeClamp => [0x05C10002, Nop, 0x00007021];

    /// <summary><c>sltiu t1,t6,0x4000; bnez t1,+2; andi t1,t6,0xFFFC; addiu t1,zero,0x3FFC</c>.</summary>
    private static uint[] EntryClamp => [0x2DC94000, 0x15200002, 0x31C9FFFC, 0x24093FFC];

    /// <summary><c>lbu v0,N(s1); nop; beqz v0,+4; sll v0,v0,24; sra v0,v0,19; lui at,0x1F80; sh v0,slot(at)</c>.</summary>
    private static uint[] ItemFill(ushort itemByte, ushort slot) =>
        [0x92220000u | itemByte, Nop, 0x10400004, 0x00021600, 0x000214C3, 0x3C011F80, 0xA4220000u | slot];

    /// <summary>
    ///     <c>lh a2,0xBF0(gp); lh a3,0xBF2(gp); lui at,0x1F80; sw a2,A(at); lui at,0x1F80; sw a3,B(at)</c>
    ///     (Apocalypse 0x8007ECE4-0x8007ED20).
    /// </summary>
    private static uint[] GlobalCopies(ushort first, ushort second) =>
        [0x87860BF0, 0x87870BF2, 0x3C011F80, 0xAC260000u | first, 0x3C011F80, 0xAC270000u | second];

    /// <summary>The pieces with 32 no-ops before, between and after them.</summary>
    private static uint[] Concat(params uint[][] pieces) =>
        [.. pieces.SelectMany(static piece => Enumerable.Repeat(Nop, 32).Concat(piece)), .. Enumerable.Repeat(Nop, 32)];

    private static PsxOrderingTable? Read(uint[] code)
    {
        var image = new byte[HeaderSize + code.Length * 4];
        Encoding.ASCII.GetBytes("PS-X EXE").CopyTo(image, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x18), LoadAddress);
        for (var index = 0; index < code.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(HeaderSize + index * 4), code[index]);
        }

        var table = PsxOrderingTableReader.Read(image, out var reason);
        Assert.Equal(table is null, reason.Length > 0);
        return table;
    }
}
