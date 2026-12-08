// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Each file's pulses and wibbles run, never run or are not read, by its name and the build's facts: SLUS_008.75's
///     named regions decide its effect files only where every call was read, and a build that reads every call but
///     names no region leaves level files without a suffix unread unless their level's trigger loads them as an
///     environment.
/// </summary>
public sealed class PsxSurfaceEffectRegionsTests
{
    private const string Runs = "runs";
    private const string Never = "never runs";
    private const string NotRead = "not read";

    /// <summary>SLUS_008.75's facts as its executable gives them.</summary>
    private static readonly PsxSurfaceEffectProfile SpiderManFinal =
        new(true, false, 256, false, false, true, false, true)
        {
            EveryCallRead = true,
            NamedRegions = PsxSurfaceEffectNamedRegions.Create(
            [
                new("expgrnd", PsxSurfaceEffectKinds.Wibbles),
                new("ring", PsxSurfaceEffectKinds.Wibbles),
                new("fire", PsxSurfaceEffectKinds.Pulses | PsxSurfaceEffectKinds.Wibbles),
                new("firedome", PsxSurfaceEffectKinds.Pulses | PsxSurfaceEffectKinds.Wibbles),
                new("firering", PsxSurfaceEffectKinds.Pulses | PsxSurfaceEffectKinds.Wibbles)
            ])
        };

    /// <summary>THPS1 final's facts: no gate or cap, no items calls, every call read and no region named.</summary>
    private static readonly PsxSurfaceEffectProfile Thps1Final = new(false, false, 256, false, false, false, false, true)
    {
        EveryCallRead = true
    };

    /// <summary>The outcome for each of SLUS_008.75's effect files and its level, object and two-player files.</summary>
    /// <param name="file">The file's name.</param>
    /// <param name="pulses">Whether the build runs its pulses.</param>
    /// <param name="wibbles">Whether the build runs its wibbles.</param>
    [Theory]
    [InlineData("ring.psx", Never, Runs)]
    [InlineData("firering.psx", Runs, Runs)]
    [InlineData("firedome.psx", Runs, Runs)]
    [InlineData("FIRE.PSX", Runs, Runs)]
    [InlineData("expgrnd.psx", Never, Runs)]
    [InlineData("expscorp.psx", Never, Never)]
    [InlineData("items.psx", Runs, Never)]
    [InlineData("L7A5_G.psx", Runs, Runs)]
    [InlineData("L7A5_O.psx", Runs, Runs)]
    [InlineData("l1a1_o2.psx", NotRead, NotRead)]
    public void SpiderManFinalRunsWhatItsCodePasses(string file, string pulses, string wibbles)
    {
        var profile = new PsxEngineProfile(6, true, null, SpiderManFinal);

        AssertOutcome(file, profile, pulses, wibbles);
    }

    /// <summary>
    ///     With a call not read, the named and the other files are not read, and the items file's wibbles, which the
    ///     render setup does not pass, keep their refusal.
    /// </summary>
    /// <param name="file">The file's name.</param>
    /// <param name="pulses">Whether the build runs its pulses.</param>
    /// <param name="wibbles">Whether the build runs its wibbles.</param>
    [Theory]
    [InlineData("ring.psx", NotRead, NotRead)]
    [InlineData("expscorp.psx", NotRead, NotRead)]
    [InlineData("items.psx", Runs, NotRead)]
    [InlineData("L7A5_O.psx", Runs, Runs)]
    public void AnUnreadCallLeavesTheNamedFilesUnread(string file, string pulses, string wibbles)
    {
        var profile = new PsxEngineProfile(6, true, null, SpiderManFinal with { EveryCallRead = false });

        AssertOutcome(file, profile, pulses, wibbles);
    }

    /// <summary>
    ///     A build that reads every call but names no region runs neither routine on the items file it never passes,
    ///     and leaves a level file without a suffix unread, as its environment region may hold it.
    /// </summary>
    /// <param name="file">The file's name.</param>
    /// <param name="pulses">Whether the build runs its pulses.</param>
    /// <param name="wibbles">Whether the build runs its wibbles.</param>
    [Theory]
    [InlineData("skhan.psx", NotRead, NotRead)]
    [InlineData("skhan_o.psx", Runs, Runs)]
    [InlineData("items.psx", Never, Never)]
    public void ABuildThatNamesNoRegionLeavesOtherFilesUnread(string file, string pulses, string wibbles)
    {
        var profile = new PsxEngineProfile(null, true, null, Thps1Final);

        AssertOutcome(file, profile, pulses, wibbles);
    }

    /// <summary>
    ///     A file its level's trigger loads with command 0x80 fills an environment region, which every build passes to
    ///     both routines, whatever its name.
    /// </summary>
    /// <param name="file">The file's name.</param>
    [Theory]
    [InlineData("skhan.psx")]
    [InlineData("skdown_2.psx")]
    [InlineData("city_1.psx")]
    public void AFileTheTriggerLoadsAsAnEnvironmentRunsBoth(string file)
    {
        var profile = new PsxEngineProfile(null, true, null, Thps1Final);

        AssertOutcome(file, profile, Runs, Runs, environment: true);
    }

    private static void AssertOutcome(string file, PsxEngineProfile profile, string pulses, string wibbles,
        bool environment = false)
    {
        Assert.Equal(Outcome(pulses), PsxSurfaceEffectRegions.Pulses(file, environment, profile, out var pulseReason));
        Assert.Equal(Outcome(wibbles), PsxSurfaceEffectRegions.Wibbles(file, environment, profile, out var wibbleReason));
        Assert.Equal(pulses == Runs, pulseReason is null);
        Assert.Equal(wibbles == Runs, wibbleReason is null);
    }

    private static PsxSurfaceEffectRun Outcome(string name) => name switch
    {
        Runs => PsxSurfaceEffectRun.Runs,
        Never => PsxSurfaceEffectRun.NeverRuns,
        NotRead => PsxSurfaceEffectRun.NotRead,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
}
