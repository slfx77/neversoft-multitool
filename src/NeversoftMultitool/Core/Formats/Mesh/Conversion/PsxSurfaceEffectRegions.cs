// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Decides whether a build runs the colour pulses and texture wibbles of one PS1 file, from the region the game
///     loads the file into.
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
///         Which file fills which region is taken from the file's name, and only partly read. Read: the items region
///         is the file spooled as "items" (THPS4: "sk4items"); in THPS2 SLUS_010.66, THPS3 and THPS4 the level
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
///         Any other file is refused with a reason: Spider-Man's named effect objects (webdome, expgrnd, ring, fire and
///         the others its frame routine passes under conditions), THPS2 final's taxi and bull (wibbled through a lookup
///         of their region by name), the two-player object files, THPS level geometry without a suffix, and every file
///         the game never passes. A file whose effects the build never runs shows its stored colour table and its
///         faces' own texture coordinates in the game; the parse keeps neither (it bakes each pulse's serialized
///         state into the colour table and puts each wibble record's base texels on its faces), so such a file is not
///         drawn here either.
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

    /// <summary>The reason the packet route cannot draw a file's pulses, or null when the build runs them.</summary>
    /// <param name="fileName">The file's name or stem.</param>
    /// <param name="profile">The build's engine profile.</param>
    /// <returns>A reason, or null.</returns>
    internal static string? PulseReason(string? fileName, PsxEngineProfile profile) => Reason(fileName, profile, pulses: true);

    /// <summary>The reason the packet route cannot draw a file's wibbles, or null when the build runs them.</summary>
    /// <param name="fileName">The file's name or stem.</param>
    /// <param name="profile">The build's engine profile.</param>
    /// <returns>A reason, or null.</returns>
    internal static string? WibbleReason(string? fileName, PsxEngineProfile profile) => Reason(fileName, profile, pulses: false);

    private static string? Reason(string? fileName, PsxEngineProfile profile, bool pulses)
    {
        if (profile.SurfaceEffects is not { } effects)
        {
            return NeversoftStrings.Get("Psx.SurfaceEffects.ExecutableNotRead");
        }

        if (profile.SurfaceEffectVariant is not { } variant)
        {
            return NeversoftStrings.Get("Psx.SurfaceEffects.VariantNotRead");
        }

        var stem = Path.GetFileNameWithoutExtension(fileName ?? string.Empty);
        if (IsOneOf(stem, ItemsStems))
        {
            return (pulses ? effects.PulsesItems : effects.WibblesItems)
                ? null
                : NeversoftStrings.Get(pulses ? "Psx.SurfaceEffects.ItemsPulsesNotRun" : "Psx.SurfaceEffects.ItemsWibblesNotRun");
        }

        if (variant == PsxSurfaceEffectVariant.GateTwoRegion255 && IsOneOf(stem, NamedLookupStems))
        {
            return NeversoftStrings.Format("Psx.SurfaceEffects.NamedLookup", stem);
        }

        if (HasSuffix(stem, ObjectSuffix) || HasSuffix(stem, ApocalypseObjectSuffix) || HasSuffix(stem, EnvironmentSuffix))
        {
            return null;
        }

        return TwoPlayerObjectEndings.Any(ending => HasSuffix(stem, ending))
            ? NeversoftStrings.Format("Psx.SurfaceEffects.TwoPlayerObject", stem)
            : NeversoftStrings.Format("Psx.SurfaceEffects.RegionNotRead", stem);
    }

    private static bool IsOneOf(string stem, string[] stems) =>
        stems.Any(candidate => stem.Equals(candidate, StringComparison.OrdinalIgnoreCase));

    private static bool HasSuffix(string stem, string suffix) =>
        stem.Length > suffix.Length && stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
}
