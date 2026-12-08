// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     The pulse clock against M3d_PreprocessPulsingColours run one render setup every second vertical blank, with its
///     byte list position and time, its walk, and GPL on the key bytes scaled by 16.
/// </summary>
public sealed class PsxPacketPulseClockTests
{
    /// <summary>A short flash, a long fade, another flash and a one-vblank key, as level fire and light pulses mix them.</summary>
    private static readonly PsxColourPulseKey[] Keys =
        [new(255, 0, 0, 4), new(0, 255, 0, 60), new(0, 0, 255, 4), new(10, 20, 30, 1)];

    private static readonly PsxVblankClock Ntsc = new(60000.0 / 1001.0, 256, false);
    private static readonly PsxVblankClock Pal = new(60000.0 / 1001.0, 307, true);

    /// <summary>
    ///     Pinned bytes of the engine walk at vertical blanks 0, 1, 3, 60 and 1000 on both clocks; at an odd vertical
    ///     blank the last render setup's bytes still stand.
    /// </summary>
    /// <param name="pal">Whether the Spider-Man 2 SLES_036.23 step of 307/256 moves the counter.</param>
    /// <param name="vblanks">Vertical blanks since the serialized state.</param>
    /// <param name="r">The red byte.</param>
    /// <param name="g">The green byte.</param>
    /// <param name="b">The blue byte.</param>
    [Theory]
    [InlineData(false, 0, 255, 0, 0)]
    [InlineData(false, 1, 255, 0, 0)]
    [InlineData(false, 3, 127, 127, 0)]
    [InlineData(false, 60, 0, 17, 237)]
    [InlineData(false, 1000, 0, 127, 127)]
    [InlineData(true, 0, 255, 0, 0)]
    [InlineData(true, 1, 255, 0, 0)]
    [InlineData(true, 3, 127, 127, 0)]
    [InlineData(true, 60, 127, 127, 0)]
    [InlineData(true, 1000, 0, 161, 93)]
    public void PulseBytesAreTheEnginesAtEachVblank(bool pal, long vblanks, byte r, byte g, byte b)
    {
        var clock = pal ? Pal : Ntsc;

        var bytes = PsxPacketPulseClock.Evaluate(Keys, 0, 0, clock.PulseTimeAt(vblanks));

        Assert.Equal((r, g, b), bytes);
        Assert.Equal(Engine(Keys, 0, 0, clock, vblanks), bytes);
    }

    /// <summary>A serialized state partway through a key walks on from there, as the first render setup does.</summary>
    /// <param name="keyIndex">The serialized list position.</param>
    /// <param name="accumulator">The serialized time, which may exceed the key's interval.</param>
    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 3)]
    [InlineData(0, 80)]
    public void SerializedStateWalksOnLikeTheEngine(byte keyIndex, byte accumulator)
    {
        foreach (var vblanks in new long[] { 0, 1, 60, 1000 })
        {
            Assert.Equal(Engine(Keys, keyIndex, accumulator, Ntsc, vblanks),
                PsxPacketPulseClock.Evaluate(Keys, keyIndex, accumulator, Ntsc.PulseTimeAt(vblanks)));
        }
    }

    /// <summary>An unlit corner's packet is the entry; a lit corner's is the entry through its stored light.</summary>
    [Fact]
    public void LitCornerTakesThePulseThroughItsLight()
    {
        var light = (R: 2048, G: 4096, B: 1024);

        Assert.Equal(new Vector4(200 / 255f, 100 / 255f, 50 / 255f, 1f), PsxPacketPulseClock.Unlit((200, 100, 50)));
        var shaded = PsxEngineLight.Shade(200, 100, 50, light);
        Assert.Equal(new Vector4(shaded.R / 255f, shaded.G / 255f, shaded.B / 255f, 1f),
            PsxPacketPulseClock.Lit((200, 100, 50), light));
    }

    /// <summary>
    ///     M3d_PreprocessPulsingColours, one render setup every second vertical blank from the serialized state, the
    ///     first at vertical blank 0 with <c>dt</c> 0: <c>dt</c> from the latched counter, the walk, the byte stores,
    ///     then GPL with sf=1 on the bytes scaled by 16.
    /// </summary>
    private static (byte R, byte G, byte B) Engine(PsxColourPulseKey[] keys, byte keyIndex, byte accumulator,
        PsxVblankClock clock, long vblanks)
    {
        int position = keyIndex;
        int time = accumulator;
        var then = clock.XblanksAt(0);
        for (var vblank = 0L; vblank <= vblanks; vblank += PsxVblankClock.VblanksPerRenderSetup)
        {
            var now = clock.XblanksAt(vblank);
            var dt = now < then ? 1u : now - then;
            then = now;
            time += (int)dt;
            while (time >= keys[position].Interval)
            {
                time -= keys[position].Interval;
                position = position + 1 == keys.Length ? 0 : position + 1;
            }
        }

        var from = keys[position];
        var to = keys[(position + 1) % keys.Length];
        var weight = (time << 12) / from.Interval;
        return (Gpl(from.R, to.R, weight), Gpl(from.G, to.G, weight), Gpl(from.B, to.B, weight));

        static byte Gpl(int from, int to, int weight)
        {
            var mac = (from << 4) + ((((to - from) << 4) * weight) >> 12);
            return (byte)Math.Clamp(mac >> 4, 0, 255);
        }
    }
}
