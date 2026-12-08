// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Reads which named files a build passes to the colour-pulse and texture-wibble routines outside the render setup,
///     and whether every call is accounted for: a hand-assembled image first, then every PlayStation executable on hand,
///     each pinned to what a Python mirror of the reader gave on 2026-12-08.
/// </summary>
public sealed class PsxSurfaceEffectRegionReaderTests(TestPaths paths)
{
    private const int HeaderSize = 0x800;
    private const uint LoadAddress = 0x80010000;
    private const uint Nop = 0;
    private const uint ReturnToCaller = 0x03E00008;

    /// <summary><c>lui gp,0x8002; addiu gp,gp,0</c>: gp is 0x80020000.</summary>
    private const uint LuiGp = 0x3C1C8002;

    private const uint AddiuGp = 0x279C0000;

    private const int Zero = 0;
    private const int At = 1;
    private const int V0 = 2;
    private const int V1 = 3;
    private const int A0 = 4;
    private const int A1 = 5;
    private const int S2 = 18;
    private const int S4 = 20;
    private const int Gp = 28;

    /// <summary>The two environment regions, the object region byte and the "alpha" region, each a global word.</summary>
    private const uint Environment0 = 0x80030000;

    private const uint Environment1 = 0x80030004;
    private const uint ObjectRegion = 0x80030008;
    private const uint AlphaRegion = 0x80030010;

    /// <summary>The gp offset of the "Beta" region's global word.</summary>
    private const ushort BetaOffset = 0x100;

    private const string SpiderManFinal = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>
    ///     The render setup and M3d_Render's pair are accounted for; alpha's global is stored after a name compare and
    ///     cleared with -1, and Beta's is stored from a named load's return, so alpha runs the wibble routine, Beta
    ///     both, and every call is read. Names are looked up without case.
    /// </summary>
    [Fact]
    public void TheNamedRegionsAreReadFromTheirStores()
    {
        var named = Read(Image(null, out var shape), shape, out var everyCallRead);

        Assert.True(everyCallRead);
        Assert.Equal(PsxSurfaceEffectNamedRegions.Create(
        [
            new("alpha", PsxSurfaceEffectKinds.Wibbles),
            new("Beta", PsxSurfaceEffectKinds.Pulses | PsxSurfaceEffectKinds.Wibbles)
        ]), named);
        Assert.Equal(PsxSurfaceEffectKinds.Wibbles, named["ALPHA"]);
        Assert.Equal(PsxSurfaceEffectKinds.None, named["gamma"]);
    }

    /// <summary>
    ///     A call whose region is loaded as a byte, a call a branch lands on, a store of another value and a byte store
    ///     into a named global each leave a call unaccounted for; Beta is still named.
    /// </summary>
    /// <param name="defect">The words added to the image.</param>
    [Theory]
    [InlineData("byte region")]
    [InlineData("entered call")]
    [InlineData("other value")]
    [InlineData("byte store")]
    public void AnUnaccountedCallIsReported(string defect)
    {
        var named = Read(Image(defect, out var shape), shape, out var everyCallRead);

        Assert.False(everyCallRead);
        Assert.Equal(PsxSurfaceEffectKinds.Pulses | PsxSurfaceEffectKinds.Wibbles, named["Beta"]);
    }

    /// <summary>
    ///     SLUS_008.75 names expgrnd and ring for the wibble routine and fire, firedome and firering for both, reads
    ///     every call, and passes the items region to the pulse routine only; expscorp is not named.
    /// </summary>
    [CorpusFact]
    public void SpiderManFinalNamesItsEffectObjects()
    {
        var path = paths.FindSampleFile(SpiderManFinal, "SLUS_008.75");
        Assert.SkipWhen(path is null, $"{SpiderManFinal} SLUS_008.75 is not available.");
        var effects = PsxEngineProfile.Read(File.ReadAllBytes(path)).SurfaceEffects;

        Assert.NotNull(effects);
        Assert.Equal(Named("expgrnd:W ring:W fire:PW firedome:PW firering:PW"), effects.NamedRegions);
        Assert.True(effects.EveryCallRead);
        Assert.True(effects.PulsesItems);
        Assert.False(effects.WibblesItems);
        Assert.Equal(PsxSurfaceEffectKinds.Pulses | PsxSurfaceEffectKinds.Wibbles, effects.NamedRegions["Fire"]);
        Assert.False(effects.NamedRegions.Contains("expscorp"));
    }

    /// <summary>Every PlayStation executable on hand gives the named regions and the call reading the Python mirror found.</summary>
    /// <param name="build">The build folder.</param>
    /// <param name="executable">The executable's file name.</param>
    /// <param name="everyCallRead">Whether every call is accounted for.</param>
    /// <param name="named">The named regions, "name:P", ":W" or ":PW" separated by spaces.</param>
    [CorpusTheory]
    [InlineData("Apocalypse (1998-10-13, PSX - Final)", "SLUS_003.73", true, "")]
    [InlineData("Spider-Man (1999-12-15, PSX - Prototype)", "PSX.EXE", false, "expgrnd:W")]
    [InlineData("Spider-Man (2000-2-4, PSX - Prototype)", "HARNESS.EXE", false, "")]
    [InlineData("Spider-Man (2000-4-29, PSX - Prototype)", "PSX.EXE", true, "expgrnd:W ring:W")]
    [InlineData("Spider-Man (2000-6-12, PSX - Prototype)", "PSX.EXE", true, "expgrnd:W ring:W fire:PW firedome:PW firering:PW")]
    [InlineData(SpiderManFinal, "SLUS_008.75", true, "expgrnd:W ring:W fire:PW firedome:PW firering:PW")]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-13, PSX - Prototype)", "SLUS_013.78", false,
        "expgrnd:W ring:W frzring:W firering:W tzrring:W firedome:PW frzdome:PW tzrdome:PW")]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "SLES_036.23", false,
        "expgrnd:W ring:W frzring:W firering:W tzrring:W firedome:PW frzdome:PW tzrdome:PW")]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", "SLUS_013.78", false,
        "expgrnd:W ring:W frzring:W firering:W tzrring:W firedome:PW frzdome:PW tzrdome:PW")]
    [InlineData("Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)", "PSX.EXE", true, "")]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", true, "")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-3-29, PSX - Prototype)", "SLUS_900.86", true, "")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-5-9, PSX - Demo)", "PSX.EXE", true, "")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-6-2, PSX - Prototype)", "SLUS_900.86", true, "")]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", false, "")]
    [InlineData("Tony Hawk's Pro Skater 3 (2001-10-3, PSX - Final)", "SLUS_014.19", false, "")]
    [InlineData("Tony Hawk's Pro Skater 4 (2002-9-28, PSX - Final)", "SLUS_014.85", false, "")]
    public void ShippedExecutablesNameTheRegionsTheirCodeStores(string build, string executable, bool everyCallRead,
        string named)
    {
        var path = paths.FindSampleFile(build, executable);
        Assert.SkipWhen(path is null, $"{build} {executable} is not available.");
        var effects = PsxEngineProfile.Read(File.ReadAllBytes(path)).SurfaceEffects;

        Assert.NotNull(effects);
        Assert.Equal(Named(named), effects.NamedRegions);
        Assert.Equal(everyCallRead, effects.EveryCallRead);
    }

    /// <summary>Parses "name:P", "name:W" and "name:PW" entries separated by spaces.</summary>
    private static PsxSurfaceEffectNamedRegions Named(string entries) => PsxSurfaceEffectNamedRegions.Create(
        entries.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(static entry =>
        {
            var parts = entry.Split(':');
            var kinds = (parts[1].Contains('P') ? PsxSurfaceEffectKinds.Pulses : PsxSurfaceEffectKinds.None) |
                        (parts[1].Contains('W') ? PsxSurfaceEffectKinds.Wibbles : PsxSurfaceEffectKinds.None);
            return new KeyValuePair<string, PsxSurfaceEffectKinds>(parts[0], kinds);
        }));

    private static PsxSurfaceEffectNamedRegions Read(byte[] image, Shape shape, out bool everyCallRead)
    {
        var code = new PsxMipsCode(image);
        return PsxSurfaceEffectRegionReader.Read(in code, shape.Wibble, shape.Pulse, shape.SetupStart, shape.SetupEnd,
            out everyCallRead);
    }

    /// <summary>
    ///     A PS-X EXE image: gp's setup, four stub routines (wibble, pulse, a name compare and a load), the render
    ///     setup's run, M3d_Render's pair, the frame calls on alpha and Beta, the region loader's compare and store of
    ///     alpha, the clear of alpha with -1, the boot load of Beta, the two strings, and one defect.
    /// </summary>
    private static byte[] Image(string? defect, out Shape shape)
    {
        var words = new List<uint> { Nop, LuiGp, AddiuGp };
        var wibble = Stub(words);
        var pulse = Stub(words);
        var compare = Stub(words);
        var load = Stub(words);
        words.AddRange(Enumerable.Repeat(Nop, 16));

        // The render setup: P(E0), P(E1), P(object byte), W(object byte).
        words.AddRange([Lui(A0, Environment0), Lw(A0, Environment0, A0)]);
        var setupStart = words.Count;
        words.AddRange([Jal(pulse), Nop, Lui(A0, Environment1), Lw(A0, Environment1, A0), Jal(pulse), Nop]);
        words.AddRange([Lui(A0, ObjectRegion), Lbu(A0, ObjectRegion, A0), Jal(pulse), Nop]);
        words.AddRange([Lui(A0, ObjectRegion), Lbu(A0, ObjectRegion, A0)]);
        var setupEnd = words.Count;
        words.AddRange([Jal(wibble), Nop, ReturnToCaller, Nop]);
        words.AddRange(Enumerable.Repeat(Nop, 16));

        // M3d_Render's pair on the environment regions.
        words.AddRange([Lui(A0, Environment0), Lw(A0, Environment0, A0), Jal(wibble), Nop]);
        words.AddRange([Lui(A0, Environment1), Lw(A0, Environment1, A0), Jal(wibble), Nop, ReturnToCaller, Nop]);

        // The frame routine: W(alpha), then W and P on Beta through gp.
        words.AddRange([Lui(A0, AlphaRegion), Lw(A0, AlphaRegion, A0)]);
        var alphaCall = words.Count;
        words.AddRange([Jal(wibble), Nop, Lw(A0, BetaOffset, Gp), Jal(wibble), Nop, Lw(A0, BetaOffset, Gp), Jal(pulse), Nop]);
        if (defect == "byte region")
        {
            words.AddRange([Lui(A0, ObjectRegion), Lbu(A0, ObjectRegion, A0), Jal(wibble), Nop]);
        }
        else if (defect == "entered call")
        {
            words.Add(Beq(Zero, Zero, alphaCall - words.Count - 1));
            words.Add(Nop);
        }

        words.AddRange([ReturnToCaller, Nop]);
        var strings = new List<uint>();
        var alphaName = AddString(strings, "alpha");
        var betaName = AddString(strings, "Beta");

        // The region loader: if (compare(name, "alpha")) alpha = slot; the beqz skips the store.
        var loaderStart = words.Count;
        words.AddRange([Nop, Nop, Nop]);
        words.AddRange([Beq(V0, Zero, 3), Nop, Lui(At, AlphaRegion), Sw(S2, AlphaRegion, At), ReturnToCaller, Nop]);

        // The clear: alpha = -1.
        words.AddRange([Addiu(S4, Zero, -1), Nop, Lui(At, AlphaRegion), Sw(S4, AlphaRegion, At), ReturnToCaller, Nop]);

        // The boot load: Beta = load("Beta").
        var bootStart = words.Count;
        words.AddRange([Nop, Nop, Jal(load), Addu(A1, Zero, Zero), Addu(S2, V0, Zero), Sw(S2, BetaOffset, Gp)]);
        words.AddRange([ReturnToCaller, Nop]);
        if (defect == "other value")
        {
            words.AddRange([Addiu(V1, Zero, 5), Lui(At, AlphaRegion), Sw(V1, AlphaRegion, At), ReturnToCaller, Nop]);
        }
        else if (defect == "byte store")
        {
            words.AddRange([Lui(At, AlphaRegion), Sb(Zero, AlphaRegion + 1, At), ReturnToCaller, Nop]);
        }

        // The strings follow the code; their addresses fill the loader's and the boot load's argument words.
        var stringsStart = words.Count;
        words.AddRange(strings);
        var alphaAddress = LoadAddress + (uint)(stringsStart + alphaName) * 4;
        var betaAddress = LoadAddress + (uint)(stringsStart + betaName) * 4;
        words[loaderStart] = Lui(A1, alphaAddress);
        words[loaderStart + 1] = Jal(compare);
        words[loaderStart + 2] = Addiu(A1, A1, (short)(alphaAddress & 0xFFFF));
        words[bootStart] = Lui(A0, betaAddress);
        words[bootStart + 1] = Addiu(A0, A0, (short)(betaAddress & 0xFFFF));

        var image = new byte[HeaderSize + words.Count * 4];
        Encoding.ASCII.GetBytes("PS-X EXE").CopyTo(image, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x18), LoadAddress);
        for (var index = 0; index < words.Count; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(HeaderSize + index * 4), words[index]);
        }

        shape = new Shape(wibble, pulse, setupStart, setupEnd);
        return image;
    }

    /// <summary>Adds a <c>jr ra; nop</c> routine and returns its first word.</summary>
    private static int Stub(List<uint> words)
    {
        var start = words.Count;
        words.AddRange([ReturnToCaller, Nop]);
        return start;
    }

    /// <summary>Adds a NUL-terminated string padded to whole words and returns its first word within the list.</summary>
    private static int AddString(List<uint> words, string text)
    {
        var start = words.Count;
        var bytes = new byte[(text.Length / 4 + 1) * 4];
        Encoding.ASCII.GetBytes(text).CopyTo(bytes, 0);
        for (var offset = 0; offset < bytes.Length; offset += 4)
        {
            words.Add(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)));
        }

        return start;
    }

    private static uint Jal(int word) => 0x0C000000 | (((LoadAddress + (uint)word * 4) >> 2) & 0x3FFFFFF);

    private static uint Lui(int target, uint address) => 0x3C000000 | ((uint)target << 16) | (address >> 16);

    private static uint Lw(int target, uint address, int baseRegister) => IType(0x23, baseRegister, target, address);

    private static uint Lbu(int target, uint address, int baseRegister) => IType(0x24, baseRegister, target, address);

    private static uint Sw(int source, uint address, int baseRegister) => IType(0x2B, baseRegister, source, address);

    private static uint Sb(int source, uint address, int baseRegister) => IType(0x28, baseRegister, source, address);

    private static uint Addiu(int target, int source, short value) => IType(0x09, source, target, (ushort)value);

    private static uint Beq(int left, int right, int offset) => IType(0x04, left, right, (ushort)(short)offset);

    private static uint Addu(int target, int left, int right) =>
        ((uint)left << 21) | ((uint)right << 16) | ((uint)target << 11) | 0x21;

    private static uint IType(uint opcode, int source, int target, uint immediate) =>
        (opcode << 26) | ((uint)source << 21) | ((uint)target << 16) | (immediate & 0xFFFF);

    /// <summary>Where the image's routines and render setup run are.</summary>
    /// <param name="Wibble">The wibble routine's first word.</param>
    /// <param name="Pulse">The pulse routine's first word.</param>
    /// <param name="SetupStart">The render setup run's first call.</param>
    /// <param name="SetupEnd">The render setup run's last call.</param>
    private sealed record Shape(int Wibble, int Pulse, int SetupStart, int SetupEnd);
}
