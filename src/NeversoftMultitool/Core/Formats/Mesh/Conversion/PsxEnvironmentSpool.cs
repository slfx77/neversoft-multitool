// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Decides whether a level's trigger script loads a PS1 file into an environment region, the pair of regions
///     (EnvRegions) whose colour pulses every build runs in its render setup and whose texture wibbles it runs while the
///     environment is drawn.
/// </summary>
/// <remarks>
///     <para>
///         Read in seven executables (Apocalypse SLUS_003.73, THPS1 1999-1-4 and SLUS_008.60, THPS2 SLUS_010.66, THPS3,
///         THPS4 and Spider-Man SLUS_008.75), against the THPS2 prototype's decomp (TRIG.cpp case 0x80, SPOOL.cpp
///         Spool_PSX and Spool_Continue): trigger command 0x80 spools its named file as an environment file, and the
///         spooler puts it in EnvRegions[0], or [1] when [0] is taken (Spider-Man: always [0], at request time). The
///         THPS1 builds, THPS4 and Spider-Man load environment files no other way. Apocalypse's level-table loader
///         (0x80011B34: roof_1, sewr_4) and the THPS2 and THPS3 per-level swap (0x8003CBD4: SKBul, SKMar, SKSS;
///         0x8003D794: aajap, aario, aaskil) load some too; those files are environment files here only when a trigger
///         also names them with 0x80.
///     </para>
///     <para>
///         The trigger is the level's own: a THPS park's, the shared trigger of a two-player or H-O-R-S-E region
///         (<see cref="MeshCompanionResolver.TryResolvePsxLevelCompanions" />), or, for an Apocalypse chunk, its
///         family's (<c>&lt;base&gt;_&lt;n&gt;</c> under <c>&lt;base&gt;_t.trg</c>). The file must be named exactly, so an
///         object bank (<c>0x8E</c>) or a spooled model (<c>0x7E</c>) never counts.
///     </para>
/// </remarks>
internal static class PsxEnvironmentSpool
{
    private const int SpoolEnvironmentOpcode = 0x80;

    /// <summary>Whether the level's trigger loads the file into an environment region.</summary>
    /// <param name="source">The file's source, used to find its level's trigger beside it.</param>
    /// <param name="fileName">The file's name.</param>
    /// <param name="levelTrigger">The level's trigger when the caller has already read it, or null.</param>
    /// <returns>True when a trigger of the level names the file with command 0x80.</returns>
    internal static bool IsSpooledAsEnvironment(AssetSource source, string fileName, TrgFile? levelTrigger)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!Path.GetExtension(fileName).Equals(".psx", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (levelTrigger is not null)
        {
            return Registers(levelTrigger, stem);
        }

        return TriggerStems(source, fileName, stem)
            .Select(levelStem => PsxLevelObjectPlacementResolver.TryLoadTriggerCompanion(source, levelStem))
            .Any(trigger => trigger is not null && Registers(trigger, stem));
    }

    /// <summary>Whether a trigger script names the file stem with command 0x80 anywhere.</summary>
    /// <param name="trigger">The parsed trigger file.</param>
    /// <param name="stem">The file name without its extension.</param>
    /// <returns>True when a 0x80 command names the stem, compared without case.</returns>
    internal static bool Registers(TrgFile trigger, string stem)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return trigger.Nodes
            .Where(static node => node.Commands != null)
            .SelectMany(static node => node.Commands!)
            .Any(command => command is { Opcode: SpoolEnvironmentOpcode, Args: [string named, ..] } &&
                            named.Equals(stem, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The stems whose trigger may load the file: its level's, else its own and an Apocalypse family's.</summary>
    private static IEnumerable<string> TriggerStems(AssetSource source, string fileName, string stem)
    {
        if (MeshCompanionResolver.TryResolvePsxLevelCompanions(source, fileName, out var companions))
        {
            yield return companions.LevelStem;
            yield break;
        }

        var separator = stem.LastIndexOf('_');
        if (separator > 0 && separator < stem.Length - 1)
        {
            yield return stem[..separator];
        }
    }
}
