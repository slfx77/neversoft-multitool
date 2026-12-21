// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     A face's ordering bias per build variant: the item byte when it is not zero, otherwise the level's global from
///     its start commands, slot C zero in a three-slot build, and every value not established named rather than dropped.
/// </summary>
public sealed class PsxOrderingBiasTests
{
    private static readonly PsxOrderingTable ThreeSlot = new(true, true, true);
    private static readonly PsxOrderingTable TwoSlot = new(false, true, true);
    private static readonly PsxOrderingTable Apocalypse = new(false, false, false);

    /// <summary>The item byte 0xFC is -4, shifted left by 5: -128; slot C reads +0x19 in a three-slot build only.</summary>
    [Fact]
    public void ANonZeroItemByteIsShiftedLeftByFive()
    {
        var item = new PsxMeshObject
        {
            FirstDepthBias = unchecked((sbyte)0xFC), SecondDepthBias = 8, ThirdDepthBias = -6
        };

        Assert.Equal(Known(PsxOrderingSlot.First, -128), PsxOrderingBias.ForFace(ThreeSlot, item, 0x2000));
        Assert.Equal(Known(PsxOrderingSlot.Second, 256), PsxOrderingBias.ForFace(ThreeSlot, item, 0x4000));
        Assert.Equal(Known(PsxOrderingSlot.Third, -192), PsxOrderingBias.ForFace(ThreeSlot, item, 0x6000));
        Assert.Equal(Known(PsxOrderingSlot.First, -128), PsxOrderingBias.ForFace(TwoSlot, item, 0x6000));
        Assert.Equal(Known(PsxOrderingSlot.None, 0), PsxOrderingBias.ForFace(TwoSlot, item, 0x0240));
    }

    /// <summary>
    ///     A zero byte takes the level's global; slot C has none and is zero. Apocalypse ignores the bytes, and a
    ///     placement whose runtime item was not read is named, except where the build reads no bytes at all.
    /// </summary>
    [Fact]
    public void AZeroByteTakesTheGlobalAndUnreadItemsAreNamed()
    {
        var zero = new PsxMeshObject();
        var item = new PsxMeshObject { FirstDepthBias = 3 };

        Assert.Equal(PsxOrderingBiasState.LevelGlobal, PsxOrderingBias.ForFace(ThreeSlot, zero, 0x2000).State);
        Assert.Equal(PsxOrderingBiasState.LevelGlobal, PsxOrderingBias.ForFace(TwoSlot, zero, 0x4000).State);
        Assert.Equal(Known(PsxOrderingSlot.Third, 0), PsxOrderingBias.ForFace(ThreeSlot, zero, 0x6000));
        Assert.Equal(PsxOrderingBiasState.LevelGlobal, PsxOrderingBias.ForFace(Apocalypse, item, 0x2000).State);
        Assert.Equal(PsxOrderingBiasState.ItemNotRead, PsxOrderingBias.ForFace(ThreeSlot, null, 0x6000).State);
        Assert.Equal(PsxOrderingBiasState.LevelGlobal, PsxOrderingBias.ForFace(Apocalypse, null, 0x4000).State);
        Assert.Equal(Known(PsxOrderingSlot.None, 0), PsxOrderingBias.ForFace(ThreeSlot, null, 0));
    }

    /// <summary>The start commands' 0xA6 and 0xA9 resolve the globals; a level without them names what is left.</summary>
    [Fact]
    public void TheLevelsStartCommandsResolveTheGlobals()
    {
        var first = PsxOrderingBias.ForFace(TwoSlot, new PsxMeshObject(), 0x2000);
        var second = PsxOrderingBias.ForFace(TwoSlot, new PsxMeshObject(), 0x4000);
        var proven = PsxOrderingBias.Read(Trigger(Command(0xA6, (ushort)0xFFE0), Command(0xA9, (ushort)128)));

        Assert.Equal(Known(PsxOrderingSlot.First, -32), proven.Resolve(first));
        Assert.Equal(Known(PsxOrderingSlot.Second, 128), proven.Resolve(second));

        var silent = PsxOrderingBias.Read(Trigger());
        Assert.Equal(PsxOrderingBiasState.FirstGlobalZeroOrOne, silent.Resolve(first).State);
        Assert.Equal(PsxOrderingBiasState.SecondGlobalCarried, silent.Resolve(second).State);

        // A later node writes another value: the level's value is not proven.
        var conflicting = Trigger(Command(0xA6, (ushort)24));
        conflicting.Nodes.Add(new TrgNode { TypeId = 6, Commands = [Command(0xA6, (ushort)42)] });
        Assert.Equal(PsxOrderingBiasState.GlobalNotProven, PsxOrderingBias.Read(conflicting).Resolve(first).State);

        Assert.Equal(PsxOrderingBiasState.StartCommandsNotRead, PsxOrderingBias.Read(null).Resolve(first).State);
        // A known bias stays as it is.
        Assert.Equal(Known(PsxOrderingSlot.Third, 0), silent.Resolve(Known(PsxOrderingSlot.Third, 0)));
    }

    [Fact]
    public void NgageGlobalsMustBeEstablishedInBothBootPaths()
    {
        var first = PsxOrderingBias.ForFace(TwoSlot, new PsxMeshObject(), 0x2000);
        var second = PsxOrderingBias.ForFace(TwoSlot, new PsxMeshObject(), 0x4000);
        var trigger = Trigger(Command(0xA6, (ushort)24));
        Assert.Equal(Known(PsxOrderingSlot.First, 24), PsxOrderingBias.Read(trigger, forNgage: true).Resolve(first));
        Assert.Equal(PsxOrderingBiasState.GlobalNotProven, PsxOrderingBias.Read(trigger, forNgage: true).Resolve(second).State);

        trigger.Nodes.Add(new TrgNode { TypeId = 15, Commands = [Command(0x8C, "Alternate")] });
        var alternate = new TrgNode { TypeId = 8, Name = "Alternate", Commands = [] };
        trigger.Nodes.Add(alternate);
        Assert.Equal(PsxOrderingBiasState.GlobalNotProven, PsxOrderingBias.Read(trigger, forNgage: true).Resolve(first).State);
        alternate.Commands = [Command(0xA6, (ushort)24)];
        Assert.Equal(Known(PsxOrderingSlot.First, 24), PsxOrderingBias.Read(trigger, forNgage: true).Resolve(first));
        Assert.Equal(Known(PsxOrderingSlot.First, 24), PsxOrderingBias.Read(trigger).Resolve(first));
    }

    private static PsxFaceBias Known(PsxOrderingSlot slot, short units) =>
        new(slot, PsxOrderingBiasState.Known, units);

    private static TrgFile Trigger(params TrgCommand[] start) => new()
    {
        FileName = "level.trg",
        Nodes =
        [
            new TrgNode { TypeId = 4, Commands = [Command(0x8C, "Start")] },
            new TrgNode { TypeId = 8, Name = "Start", Commands = [.. start] }
        ]
    };

    private static TrgCommand Command(int opcode, object value) => new() { Opcode = opcode, Args = [value] };
}
