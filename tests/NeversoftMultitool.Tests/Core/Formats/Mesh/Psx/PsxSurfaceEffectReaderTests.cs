// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads how a build runs colour pulses and texture wibbles from its executable's code: hand-assembled routines
///     first, then every PlayStation executable on hand, each pinned to the variant, clock, video mode and lit helper
///     the hand reading of 2026-12-07 found for it.
/// </summary>
public sealed class PsxSurfaceEffectReaderTests(TestPaths paths)
{
    private const int HeaderSize = 0x800;
    private const uint LoadAddress = 0x80010000;
    private const uint Nop = 0;
    private const uint ReturnToCaller = 0x03E00008;

    /// <summary><c>cop2 GPL</c> with sf=1.</summary>
    private const uint Gpl = 0x4BA8003E;

    /// <summary><c>swc2 $22,0(a0)</c>: the colour FIFO stored into the colour table.</summary>
    private const uint StoreColour = 0xE8960000;

    /// <summary><c>slti t0,t0,16</c>: one tile-wrap loop's cap.</summary>
    private const uint CapTest = 0x29080010;

    /// <summary><c>addiu v0,zero,255</c> and <c>beq a0,v0,+16</c>: the region-255 test.</summary>
    private const uint Region255 = 0x240200FF;

    private const uint BranchOnRegion = 0x10820010;

    /// <summary><c>lui gp,0x8002; addiu gp,gp,0</c>: gp is 0x80020000.</summary>
    private const uint LuiGp = 0x3C1C8002;

    private const uint AddiuGp = 0x279C0000;

    /// <summary>The gp offsets of XblanksNow, XblanksThen, the accumulator and Xblanks.</summary>
    private const ushort Now = 0x10;

    private const ushort Then = 0x14;
    private const ushort AccumulatorWord = 0x100;
    private const ushort Xblanks = 0x104;

    /// <summary><c>addiu a0,zero,mode</c>, and <c>addu a0,s0,zero</c> for a mode passed in a register.</summary>
    private const uint LoadA0 = 0x24040000;

    private const uint PassRegister = 0x02002021;
    private const int RegisterMode = -1;

    private const string NorthAmerica = "Sony Computer Entertainment Inc. for North America area";
    private const string Europe = "Sony Computer Entertainment Inc. for Europe area";

    /// <summary>
    ///     The render setup's latch: <c>lw v1,Now(gp); lw v0,Xblanks(gp); sw v1,Then(gp); sw v0,Now(gp)</c>.
    /// </summary>
    private static readonly uint[] Latch = [0x8F830000u | Now, 0x8F820000u | Xblanks, 0xAF830000u | Then, 0xAF820000u | Now];

    /// <summary>SetVideoMode: <c>lui v0; lw v0,0x10(v0); lui at; jr ra; sw a0,0x10(at)</c>.</summary>
    private static readonly uint[] Setter = [0x3C028003, 0x8C420010, 0x3C018003, ReturnToCaller, 0xAC240010];

    /// <summary>GetVideoMode on the setter's word.</summary>
    private static readonly uint[] Getter = [0x3C028003, 0x8C420010, ReturnToCaller, Nop];

    /// <summary>A GetVideoMode that returns 0: <c>addi v0,zero,0; nop; jr ra</c>.</summary>
    private static readonly uint[] ZeroGetter = [0x20020000, Nop, ReturnToCaller, Nop];

    /// <summary>ProcessPolys' lit helper: <c>DCPL; andi t0,t0,0x3FC; addu t0,t0,s4; lw t0,0(t0); mtc2 t0,$6</c>.</summary>
    private static readonly uint[] LitHelper = [0x4A680029, 0x310803FC, 0x01144021, 0x8D080000, 0x48883000, ReturnToCaller, Nop];

    /// <summary>
    ///     Each fact is read from the structure that holds it; the image calls the routines only from the render setup,
    ///     so every call is read and no region is named.
    /// </summary>
    /// <param name="caps">Whether the wibble routine caps its tile wrap.</param>
    /// <param name="region255">Whether both routines return on region 255.</param>
    /// <param name="pulses">How many pulse calls the render setup makes.</param>
    /// <param name="wibbles">How many wibble calls follow them.</param>
    /// <param name="step">The accumulator step, or 256 with no accumulator.</param>
    /// <param name="accumulates">Whether the image holds the accumulator.</param>
    [Theory]
    [InlineData(false, false, 3, 1, 256, false)]
    [InlineData(true, false, 4, 2, 256, false)]
    [InlineData(true, false, 4, 1, 256, true)]
    [InlineData(true, false, 4, 1, 307, true)]
    [InlineData(true, true, 4, 2, 256, false)]
    public void ReadsTheFactsTheCodeHolds(bool caps, bool region255, int pulses, int wibbles, int step, bool accumulates)
    {
        var profile = PsxSurfaceEffectReader.Read(Image(new Shape(caps, region255, pulses, wibbles)
        {
            AccumulatorStep = accumulates ? step : null
        }));

        Assert.Equal(new PsxSurfaceEffectProfile(caps, region255, step, accumulates, false, pulses == 4, wibbles == 2, false)
        {
            EveryCallRead = true
        }, profile);
    }

    /// <summary>A second pulse routine, or two routines that disagree on region 255, give no facts.</summary>
    [Fact]
    public void AmbiguousRoutinesGiveNoFacts()
    {
        var doubled = Image(new Shape(true, false, 4, 2) { ExtraWords = [Gpl, StoreColour] });
        var disagreeing = Image(new Shape(true, false, 4, 2) { WibbleRegion255Only = true });

        Assert.Null(PsxSurfaceEffectReader.Read(doubled));
        Assert.Null(PsxSurfaceEffectReader.Read(disagreeing));
    }

    /// <summary>A 255 constant at a routine's entry without the branch on a0 is no region test.</summary>
    [Fact]
    public void A255WithoutItsBranchIsNoRegionTest()
    {
        var profile = PsxSurfaceEffectReader.Read(Image(new Shape(true, true, 4, 2) { Region255Branches = false }));

        Assert.False(Assert.IsType<PsxSurfaceEffectProfile>(profile).ReturnsOnRegion255);
    }

    /// <summary>A render setup that is not three or four pulse calls then one or two wibble calls gives no facts.</summary>
    /// <param name="pulses">How many pulse calls the run makes.</param>
    /// <param name="wibbles">How many wibble calls follow them.</param>
    [Theory]
    [InlineData(2, 1)]
    [InlineData(3, 2)]
    [InlineData(5, 1)]
    [InlineData(4, 3)]
    public void AnUnknownRenderSetupGivesNoFacts(int pulses, int wibbles)
    {
        Assert.Null(PsxSurfaceEffectReader.Read(Image(new Shape(true, false, pulses, wibbles))));
    }

    /// <summary>
    ///     The clock is read only from the render setup's latch and the code that writes the latched counter: no
    ///     latch, no write, or a counter written both plainly and as an accumulator give no facts, while an
    ///     accumulator on some other word does not matter.
    /// </summary>
    [Fact]
    public void TheClockIsReadFromTheLatchedCounter()
    {
        Assert.Null(PsxSurfaceEffectReader.Read(Image(new Shape(true, false, 4, 1) { Latched = false })));
        Assert.Null(PsxSurfaceEffectReader.Read(Image(new Shape(true, false, 4, 1) { Counted = false })));
        Assert.Null(PsxSurfaceEffectReader.Read(Image(new Shape(true, false, 4, 1)
        {
            AccumulatorStep = 256, ExtraWords = Increment(Xblanks)
        })));
        var other = PsxSurfaceEffectReader.Read(Image(new Shape(true, false, 4, 1)
        {
            ExtraWords = Accumulator(307, 0x200)
        }));
        Assert.Equal((256, false), (other!.XblankStep, other.Accumulates));
    }

    /// <summary>
    ///     The display is PAL only where SetVideoMode is called with 1 and GetVideoMode reads its word, whatever the
    ///     header's region; a getter that returns 0 keeps NTSC, and a mode passed in a register is not read.
    /// </summary>
    [Fact]
    public void TheVideoModeIsReadFromTheCode()
    {
        static PsxSurfaceEffectProfile? Read(Shape shape) => PsxSurfaceEffectReader.Read(Image(shape));
        var shape = new Shape(true, false, 4, 1);

        Assert.False(Read(shape with { Marker = Europe })!.PalVideo);
        Assert.True(Read(shape with { VideoMode = 1 })!.PalVideo);
        Assert.Equal(50.0, Read(shape with { VideoMode = 1 })!.VblanksPerSecond);
        Assert.False(Read(shape with { VideoMode = 0, Marker = Europe })!.PalVideo);
        Assert.False(Read(shape with { VideoMode = 1, ZeroGetter = true, Marker = Europe })!.PalVideo);
        Assert.Null(Read(shape with { VideoMode = RegisterMode }));
    }

    /// <summary>The lit helper that reads a corner's colour-table entry is found when the image holds it once.</summary>
    [Fact]
    public void TheLitHelperIsReadWhenPresent()
    {
        var shape = new Shape(true, false, 4, 1);

        Assert.False(PsxSurfaceEffectReader.Read(Image(shape))!.LightsColourTableEntries);
        Assert.True(PsxSurfaceEffectReader.Read(Image(shape with { ExtraWords = LitHelper }))!.LightsColourTableEntries);
        Assert.False(PsxSurfaceEffectReader.Read(Image(shape with { ExtraWords = [.. LitHelper, .. LitHelper] }))!
            .LightsColourTableEntries);
    }

    /// <summary>The facts map onto the six variants whatever the video mode, and onto none for a combination no executable on hand has.</summary>
    [Fact]
    public void FactsMapOntoTheSixVariants()
    {
        static PsxSurfaceEffectProfile Facts(bool caps, bool region255, int step, bool pal) =>
            new(caps, region255, step, step != 256, pal, true, true, true);

        Assert.Equal(PsxSurfaceEffectVariant.NoGate, Facts(false, false, 256, false).Variant(null));
        Assert.Equal(PsxSurfaceEffectVariant.NoGate, Facts(false, false, 256, true).Variant(null));
        Assert.Equal(PsxSurfaceEffectVariant.NoGateCapped, Facts(true, false, 256, false).Variant(null));
        Assert.Equal(PsxSurfaceEffectVariant.GateSix, Facts(true, false, 256, false).Variant(6));
        Assert.Equal(PsxSurfaceEffectVariant.GateSixPalClock, Facts(true, false, 307, false).Variant(6));
        Assert.Equal(PsxSurfaceEffectVariant.GateSixPalClock, Facts(true, false, 307, true).Variant(6));
        Assert.Equal(PsxSurfaceEffectVariant.GateTwo, Facts(true, false, 256, false).Variant(2));
        Assert.Equal(PsxSurfaceEffectVariant.GateTwoRegion255, Facts(true, true, 256, false).Variant(2));
        Assert.Null(Facts(false, false, 256, false).Variant(6));
        Assert.Null(Facts(true, true, 256, false).Variant(6));
        Assert.Null(Facts(true, false, 307, false).Variant(2));
    }

    /// <summary>
    ///     Every PlayStation executable on hand gives the variant, render-setup calls, clock, video mode and lit helper
    ///     the hand reading found: the routine addresses of each were checked against compare.txt row by row, and the
    ///     video modes against frames/compare.txt. The 2000-2-4 disc's launcher has no routines.
    /// </summary>
    /// <param name="build">The build folder.</param>
    /// <param name="executable">The executable's file name.</param>
    /// <param name="variant">The expected variant number, or 0 for no facts.</param>
    /// <param name="itemsPulse">Whether the render setup passes the items region to the pulse routine.</param>
    /// <param name="itemsWibble">Whether it passes the items region to the wibble routine.</param>
    /// <param name="step">The accumulator step, or 256 for a plain counter.</param>
    /// <param name="accumulates">Whether Xblanks is the top of an accumulator.</param>
    /// <param name="pal">Whether the code sets a PAL display.</param>
    /// <param name="lit">Whether ProcessPolys' lit helper reads the colour table.</param>
    [CorpusTheory]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73", 1, false, false, 256, false, false, false)]
    [InlineData("Spider-Man (1999-12-15, PSX - Prototype)", "PSX.EXE", 2, true, true, 256, false, false, true)]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "HARNESS.EXE", 1, true, true, 256, false, true, true)]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "SCED_026.36", 0, false, false, 256, false, false, false)]
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", "PSX.EXE", 3, true, true, 256, false, false, true)]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", "PSX.EXE", 3, true, false, 256, false, false, true)]
    [InlineData("Spider-Man (2000-9-1, PSX - Final)", "SLUS_008.75", 3, true, false, 256, false, false, true)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)", "SLUS_013.78", 3, true, false, 256, true, false, true)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "SLES_036.23", 4, true, false, 307, true, false, true)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", "SLUS_013.78", 3, true, false, 256, false, false, true)]
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "PSX.EXE", 1, false, false, 256, false, false, true)]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", 1, false, false, 256, false, false, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "SLUS_900.86", 3, true, true, 256, false, false, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE", 5, true, true, 256, false, false, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-6-2, PSX - Prototype)", "SLUS_900.86", 3, true, true, 256, false, false, true)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", 6, true, true, 256, false, false, true)]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", 6, true, true, 256, false, false, true)]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", 6, true, true, 256, false, false, true)]
    public void ShippedExecutablesGiveTheirBuildsSurfaceEffects(string build, string executable, int variant,
        bool itemsPulse, bool itemsWibble, int step, bool accumulates, bool pal, bool lit)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} {executable} is not available.");
        var profile = PsxEngineProfile.Read(File.ReadAllBytes(path));
        if (variant == 0)
        {
            Assert.Null(profile.SurfaceEffects);
            Assert.Null(profile.SurfaceEffectVariant);
            return;
        }

        Assert.Equal((PsxSurfaceEffectVariant)variant, profile.SurfaceEffectVariant);
        var effects = profile.SurfaceEffects!;
        Assert.Equal((itemsPulse, itemsWibble, step, accumulates, pal, lit), (effects.PulsesItems, effects.WibblesItems,
            effects.XblankStep, effects.Accumulates, effects.PalVideo, effects.LightsColourTableEntries));
        Assert.Equal(pal ? 50.0 : 60000.0 / 1001.0, effects.VblanksPerSecond);
    }

    /// <summary>
    ///     A PS-X EXE image: gp's setup, two helpers, the wibble routine that calls each four times, the pulse routine,
    ///     the render setup's latch and run of calls, the counter the callback writes, and the optional video-mode
    ///     pair, after a header with the region marker.
    /// </summary>
    private static byte[] Image(Shape shape)
    {
        var words = new List<uint> { Nop, LuiGp, AddiuGp };
        var uWibble = words.Count;
        words.AddRange([Nop, Nop, ReturnToCaller, Nop]);
        var vWibble = words.Count;
        words.AddRange([Nop, Nop, ReturnToCaller, Nop]);
        var wibble = words.Count;
        if (shape.Region255 || shape.WibbleRegion255Only)
        {
            words.AddRange([Region255, shape.Region255Branches ? BranchOnRegion : Nop]);
        }

        for (var call = 0; call < 4; call++)
        {
            words.AddRange([Call(uWibble), Nop, Call(vWibble), Nop]);
        }

        if (shape.Caps)
        {
            words.AddRange([CapTest, Nop, CapTest, Nop]);
        }

        words.AddRange([ReturnToCaller, Nop]);
        var pulse = words.Count;
        if (shape.Region255)
        {
            words.AddRange([Region255, shape.Region255Branches ? BranchOnRegion : Nop]);
        }

        words.AddRange([Nop, Gpl, Nop, StoreColour, ReturnToCaller, Nop]);
        words.AddRange(shape.Latched ? Latch : [Nop, Nop, Nop, Nop]);
        words.AddRange(Enumerable.Repeat(Nop, 28));
        for (var call = 0; call < shape.Pulses; call++)
        {
            words.AddRange([Call(pulse), Nop]);
        }

        for (var call = 0; call < shape.Wibbles; call++)
        {
            words.AddRange([Call(wibble), Nop]);
        }

        words.AddRange(Enumerable.Repeat(Nop, 32));
        if (shape.AccumulatorStep is { } step)
        {
            words.AddRange(Accumulator(step, AccumulatorWord));
        }
        else if (shape.Counted)
        {
            words.AddRange(Increment(Xblanks));
        }

        words.AddRange(Enumerable.Repeat(Nop, 32));
        if (shape.VideoMode is { } mode)
        {
            var setter = words.Count;
            words.AddRange(Setter);
            words.AddRange(shape.ZeroGetter ? ZeroGetter : Getter);
            words.AddRange([Nop, Call(setter), mode == RegisterMode ? PassRegister : LoadA0 | (uint)mode, Nop]);
        }

        words.AddRange(shape.ExtraWords);
        words.AddRange(Enumerable.Repeat(Nop, 8));
        var image = new byte[HeaderSize + words.Count * 4];
        Encoding.ASCII.GetBytes("PS-X EXE").CopyTo(image, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x18), LoadAddress);
        Encoding.ASCII.GetBytes(shape.Marker).CopyTo(image, 0x4C);
        for (var index = 0; index < words.Count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(HeaderSize + index * 4), words[index]);
        }

        return image;
    }

    /// <summary>The callback's plain counter: <c>lw v0,word(gp); addiu v0,v0,1; sw v0,word(gp)</c>.</summary>
    private static uint[] Increment(ushort word) => [0x8F820000u | word, Nop, 0x24420001, 0xAF820000u | word];

    /// <summary>
    ///     The callback's accumulator: <c>lw v0,acc(gp); addiu v0,v0,step; sw v0,acc(gp); lw v1,acc(gp);
    ///     srl v1,v1,8; sw v1,acc+4(gp)</c>, so Xblanks is the word after it.
    /// </summary>
    private static uint[] Accumulator(int step, ushort offset) =>
    [
        0x8F820000u | offset, Nop, 0x24420000u | (uint)step, 0xAF820000u | offset, 0x8F830000u | offset, Nop,
        0x00031A02, 0xAF830000u | (uint)(offset + 4)
    ];

    private static uint Call(int word) => 0x0C000000 | (((LoadAddress + (uint)word * 4) >> 2) & 0x3FFFFFF);

    /// <summary>What one hand-assembled image holds.</summary>
    /// <param name="Caps">Whether the wibble routine caps its tile wrap.</param>
    /// <param name="Region255">Whether both routines test region 255.</param>
    /// <param name="Pulses">How many pulse calls the render setup makes.</param>
    /// <param name="Wibbles">How many wibble calls follow them.</param>
    private sealed record Shape(bool Caps, bool Region255, int Pulses, int Wibbles)
    {
        /// <summary>Whether each 255 test is followed by its branch on a0.</summary>
        internal bool Region255Branches { get; init; } = true;

        /// <summary>Whether only the wibble routine tests region 255.</summary>
        internal bool WibbleRegion255Only { get; init; }

        /// <summary>Whether the render setup latches XblanksNow before its calls.</summary>
        internal bool Latched { get; init; } = true;

        /// <summary>Whether the callback writes Xblanks plainly when there is no accumulator.</summary>
        internal bool Counted { get; init; } = true;

        /// <summary>The accumulator's step, or null for the plain counter.</summary>
        internal int? AccumulatorStep { get; init; }

        /// <summary>The constant SetVideoMode is called with, <see cref="RegisterMode" />, or null for no setter.</summary>
        internal int? VideoMode { get; init; }

        /// <summary>Whether GetVideoMode returns 0 instead of reading the setter's word.</summary>
        internal bool ZeroGetter { get; init; }

        /// <summary>The header's region marker.</summary>
        internal string Marker { get; init; } = NorthAmerica;

        /// <summary>Words appended at the end of the code.</summary>
        internal uint[] ExtraWords { get; init; } = [];
    }
}
