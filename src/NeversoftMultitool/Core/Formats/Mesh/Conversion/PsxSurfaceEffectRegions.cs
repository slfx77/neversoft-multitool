// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Decides whether a build runs the colour pulses and the texture wibbles of one PS1 file, from the region the
///     game loads the file into: it runs them, it never runs them, or which of the two was not read.
/// </summary>
/// <remarks>
///     <para>
///         Both routines return at once for region -1 and run only on the regions their callers pass. Every
///         executable on hand passes, in M3d_RenderSetup, both environment regions and the object region to the pulse
///         routine and the object region to the wibble routine, and passes both environment regions to the wibble
///         routine while the environment is drawn. The items region is passed to the pulse routine when the render
///         setup makes a fourth pulse call and to the wibble routine when it makes a second wibble call
///         (<see cref="PsxSurfaceEffectProfile.PulsesItems" />, <see cref="PsxSurfaceEffectProfile.WibblesItems" />):
///         Apocalypse and THPS1 make neither; Spider-Man 2000-6-12, SLUS_008.75 and Spider-Man 2 make the pulse call
///         only.
///     </para>
///     <para>
///         Which file fills which region is read where the level's trigger script says it: a file the trigger loads
///         with command 0x80 fills an environment region in every build read (<see cref="PsxEnvironmentSpool" />), so
///         a level's own geometry runs both routines whatever its name. Otherwise it is taken from the file's name, and
///         only partly read. Read: the items region is the file spooled as "items" (THPS4: "sk4items"); in THPS2 SLUS_010.66, THPS3 and THPS4 the level
///         script's trigger command 0x8E names "&lt;level&gt;_O" as the object region, in 20 of 25, 10 of 14 and 9 of
///         13 levels' trigger files, after the items load has set it to 255. THPS2's prototypes and demo also set it
///         only through 0x8E. Inferred, not read: that <c>*_g</c> is an environment region in every build (no build
///         ties its environment regions to a name; Apocalypse and THPS2 final fill them from a level table, Spider-Man
///         final from its loader's second argument), and that <c>*_o</c> (Apocalypse: <c>*_obj</c>) is the object
///         region in Apocalypse, THPS1, Spider-Man and Spider-Man 2, whose scripts' names were not read. So an object
///         file is drawn animated in every build, although the game keeps its effects still in a level whose script
///         never names it: the five, four and four trigger files without 0x8E in THPS2 final, THPS3 and THPS4 (not
///         identified by level), and generated parks, which skip the script (the region stays 255 there in those
///         three builds).
///     </para>
///     <para>
///         Also not drawn as the game would: Spider-Man SLUS_008.75 never sets its second environment region (it
///         stays -1), so a second environment file there would be still; Spider-Man 2 skips the render setup's whole
///         effect block while a state word is non-zero (0x800C2618, 0x800C2818, 0x800C2610 in its three builds; the
///         state's meaning was not read); and Spider-Man 1999-12-15 skips the frame routine that calls the render
///         setup while 0x800D0AF0 is non-zero (its meaning was not read either).
///     </para>
///     <para>
///         Spider-Man's frame routine also passes the regions of named effect objects, under conditions, and its code
///         names them (<see cref="PsxSurfaceEffectProfile.NamedRegions" />): SLUS_008.75 passes expgrnd and ring to the
///         wibble routine and fire, firedome and firering to both. Where every call to the two routines was read
///         (<see cref="PsxSurfaceEffectProfile.EveryCallRead" />), a named file runs the routines it is named for and
///         never the other, the items file never runs a routine its render setup does not pass it, and, in a build
///         that names regions, any other file that is not an environment, object or two-player object file never runs
///         either (SLUS_008.75: expscorp). That last rule rests on the environment regions holding the <c>*_g</c>
///         files, which Spider-Man's level scripts load with trigger command 0x80. Apocalypse, THPS1 and the THPS2
///         prototypes and demo also have every call read but name no region, and they fill their environment regions
///         with level files without a suffix, so there such a file stays unread unless its level's trigger loads it.
///     </para>
///     <para>
///         Where not every call was read, a file is refused with a reason unless it is an environment or object file,
///         or the items file and its render setup passes the routine: Spider-Man's named effect objects (webdome in the
///         1999-12-15 and 2000-2-4 builds; Spider-Man 2's rings and domes, beside its object list), THPS2 final's taxi
///         and bull (wibbled through a lookup of their region by name), the two-player object files, level geometry
///         without a suffix that no trigger on hand loads, every other file, and the items file's routines its render setup does not pass.
///     </para>
///     <para>
///         A file whose effects never run shows its stored colour table and its faces' own texture coordinates in the
///         game. The parse bakes each pulse's serialized state into the colour table, which differs from the stored
///         words (firering's index 1 is stored as (168,63,0) and starts its pulse at (110,10,0)), so a pulse that never
///         runs is refused. It puts each wibble record's base texels on its faces, but keeps whether each face stored
///         them as its own (<see cref="PsxFace.StoredCoordinatesMatchWibbleBase" />), so a wibble that never runs is
///         drawn still where every face did; every wibbled face of the Spider-Man final files did.
///     </para>
///     <para>
///         Known limits in SLUS_008.75, whose named calls are read but not their conditions (each condition holds
///         exactly while the object that draws the file exists). Expgrnd's model 2 is drawn scrolling, while the game
///         scrolls it only while a thug-grenade explosion (class A, 0x8001DA78) is alive; only the script command at
///         0x8003CFAC places that model, and whether any level does was not read. A pulse pauses in the game while its
///         object is absent (its time accrues only on frames the call runs); here it starts from the serialized state,
///         as on the object's first appearance after a level load. The wibble phase follows the absolute counter, so
///         the game's phase depends on the time since boot, and any start is one the game can show. The ring object
///         also deforms its mesh in code (constructor 0x80020BE0, destructor 0x80020E7C), which was not read. The CD
///         overlays' calls are not read (<see cref="PsxSurfaceEffectRegionReader" />): torch.bin wibbles torch.psx,
///         which the character route draws, and the front end's shell.bin its viewed object and the fire region.
///     </para>
/// </remarks>
internal static class PsxSurfaceEffectRegions
{
    private const string EnvironmentSuffix = "_g";
    private const string ObjectSuffix = "_o";
    private const string ApocalypseObjectSuffix = "_obj";

    /// <summary>The items file's stems: "items", and THPS4's "sk4items".</summary>
    private static readonly string[] ItemsStems = ["items", "sk4items"];

    /// <summary>The files THPS2 SLUS_010.66, THPS3 and THPS4 wibble through a lookup of their region by name.</summary>
    private static readonly string[] NamedLookupStems = ["c_taxi", "c_bull"];

    /// <summary>
    ///     The two-player object files' endings: "&lt;level&gt;_O2" (THPS2 SLUS_010.66), "aaDnhl2o" (THPS3) and
    ///     "a9xxx_2O" (THPS4).
    /// </summary>
    private static readonly string[] TwoPlayerObjectEndings = ["_o2", "2o"];

    /// <summary>Whether the build runs a file's colour pulses.</summary>
    /// <param name="fileName">The file's name or stem.</param>
    /// <param name="environment">
    ///     Whether the level's trigger loads the file into an environment region (<see cref="PsxEnvironmentSpool" />).
    /// </param>
    /// <param name="profile">The build's engine profile.</param>
    /// <param name="reason">
    ///     Null when the pulses run; otherwise why the packet route cannot draw them: what was not read, or, for pulses
    ///     that never run, that the parse does not keep the stored colour table.
    /// </param>
    /// <returns>The outcome.</returns>
    internal static PsxSurfaceEffectRun Pulses(string? fileName, bool environment, PsxEngineProfile profile,
        out string? reason) =>
        Decide(fileName, environment, profile, PsxSurfaceEffectKinds.Pulses, out reason);

    /// <summary>Whether the build runs a file's texture wibbles.</summary>
    /// <param name="fileName">The file's name or stem.</param>
    /// <param name="environment">
    ///     Whether the level's trigger loads the file into an environment region (<see cref="PsxEnvironmentSpool" />).
    /// </param>
    /// <param name="profile">The build's engine profile.</param>
    /// <param name="reason">
    ///     Null when the wibbles run; otherwise what was not read, or, for wibbles that never run, the reason the packet
    ///     route gives when a wibbled face did not store its record's base texels as its own coordinates.
    /// </param>
    /// <returns>The outcome.</returns>
    internal static PsxSurfaceEffectRun Wibbles(string? fileName, bool environment, PsxEngineProfile profile,
        out string? reason) =>
        Decide(fileName, environment, profile, PsxSurfaceEffectKinds.Wibbles, out reason);

    private static PsxSurfaceEffectRun Decide(string? fileName, bool environment, PsxEngineProfile profile,
        PsxSurfaceEffectKinds kind, out string? reason)
    {
        reason = null;
        if (profile.SurfaceEffects is not { } effects)
        {
            reason = NeversoftStrings.Get("Psx.SurfaceEffects.ExecutableNotRead");
            return PsxSurfaceEffectRun.NotRead;
        }

        if (profile.SurfaceEffectVariant is not { } variant)
        {
            reason = NeversoftStrings.Get("Psx.SurfaceEffects.VariantNotRead");
            return PsxSurfaceEffectRun.NotRead;
        }

        // Every build passes both environment regions to the pulse routine in its render setup and to the wibble
        // routine while the environment is drawn.
        if (environment)
        {
            return PsxSurfaceEffectRun.Runs;
        }

        var pulses = kind == PsxSurfaceEffectKinds.Pulses;
        var stem = Path.GetFileNameWithoutExtension(fileName ?? string.Empty);
        if (IsOneOf(stem, ItemsStems))
        {
            if (pulses ? effects.PulsesItems : effects.WibblesItems)
            {
                return PsxSurfaceEffectRun.Runs;
            }

            if (effects.EveryCallRead)
            {
                return NeverRuns(stem, true, pulses, out reason);
            }

            reason = NeversoftStrings.Get(pulses ? "Psx.SurfaceEffects.ItemsPulsesNotRun" : "Psx.SurfaceEffects.ItemsWibblesNotRun");
            return PsxSurfaceEffectRun.NotRead;
        }

        if (variant == PsxSurfaceEffectVariant.GateTwoRegion255 && IsOneOf(stem, NamedLookupStems))
        {
            reason = NeversoftStrings.Format("Psx.SurfaceEffects.NamedLookup", stem);
            return PsxSurfaceEffectRun.NotRead;
        }

        if (HasSuffix(stem, ObjectSuffix) || HasSuffix(stem, ApocalypseObjectSuffix) || HasSuffix(stem, EnvironmentSuffix))
        {
            return PsxSurfaceEffectRun.Runs;
        }

        if (effects.EveryCallRead && effects.NamedRegions.Contains(stem))
        {
            return (effects.NamedRegions[stem] & kind) != 0
                ? PsxSurfaceEffectRun.Runs
                : NeverRuns(stem, false, pulses, out reason);
        }

        if (TwoPlayerObjectEndings.Any(ending => HasSuffix(stem, ending)))
        {
            reason = NeversoftStrings.Format("Psx.SurfaceEffects.TwoPlayerObject", stem);
            return PsxSurfaceEffectRun.NotRead;
        }

        if (effects.EveryCallRead && effects.NamedRegions.Count != 0)
        {
            return NeverRuns(stem, false, pulses, out reason);
        }

        reason = NeversoftStrings.Format("Psx.SurfaceEffects.RegionNotRead", stem);
        return PsxSurfaceEffectRun.NotRead;
    }

    /// <summary>A routine the build never runs on the file, with the reason the packet route gives if it cannot draw the stored state.</summary>
    private static PsxSurfaceEffectRun NeverRuns(string stem, bool items, bool pulses, out string reason)
    {
        reason = !pulses
            ? NeversoftStrings.Format("Psx.SurfaceEffects.NeverRunWibbleCoordinates", stem)
            : items
                ? NeversoftStrings.Get("Psx.SurfaceEffects.ItemsPulsesNotRun")
                : NeversoftStrings.Format("Psx.SurfaceEffects.NeverRunPulses", stem);
        return PsxSurfaceEffectRun.NeverRuns;
    }

    private static bool IsOneOf(string stem, string[] stems) =>
        stems.Any(candidate => stem.Equals(candidate, StringComparison.OrdinalIgnoreCase));

    private static bool HasSuffix(string stem, string suffix) =>
        stem.Length > suffix.Length && stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
}
