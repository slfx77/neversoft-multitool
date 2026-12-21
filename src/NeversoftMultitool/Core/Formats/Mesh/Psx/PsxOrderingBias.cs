// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>What a face's ordering bias is, as far as the files and the executable establish it.</summary>
internal enum PsxOrderingBiasState : byte
{
    /// <summary>The bias is <see cref="PsxFaceBias.Units" />.</summary>
    Known,

    /// <summary>The bias is the level's global for the face's slot, which <see cref="PsxOrderingBias" /> resolves.</summary>
    LevelGlobal,

    /// <summary>
    ///     The face selects a slot, and the build fills slots from item bytes, but the bytes of the runtime item this
    ///     placement draws were not read (objects and items created at trigger nodes).
    /// </summary>
    ItemNotRead,

    /// <summary>
    ///     Global A, and no command of the level's trigger sets it: 0 on the first level after boot and 1 after any
    ///     level has ended (each build's level end stores 1, findings C3).
    /// </summary>
    FirstGlobalZeroOrOne,

    /// <summary>
    ///     Global B, and no command of the level's trigger sets it: 0 after boot, else whatever an earlier level's
    ///     0xA9 or the park editor left, since no level end resets it (THPS2 SLUS_900.86 PlayAway).
    /// </summary>
    SecondGlobalCarried,

    /// <summary>The level's trigger sets the global, but its value when the level starts is not proven.</summary>
    GlobalNotProven,

    /// <summary>The level's trigger script was not read, so its start commands are unknown.</summary>
    StartCommandsNotRead
}

/// <summary>The ordering bias of one face: the slot its flags select, what is known of the value, and the value.</summary>
/// <param name="Slot">The slot the face's flags select in its build.</param>
/// <param name="State">Whether <paramref name="Units" /> is the bias, or why it is not known.</param>
/// <param name="Units">The bias in raw depth units when <paramref name="State" /> is Known; 0 otherwise.</param>
internal readonly record struct PsxFaceBias(PsxOrderingSlot Slot, PsxOrderingBiasState State, short Units)
{
    /// <summary>Whether <see cref="Units" /> is the bias the game adds.</summary>
    internal bool IsKnown => State == PsxOrderingBiasState.Known;
}

/// <summary>
///     The ordering bias of every face of one PlayStation level: the build's slot layout and item bytes
///     (<see cref="PsxOrderingTable" />), and the two globals the level's start commands set.
/// </summary>
/// <remarks>
///     <para>
///         M3d_Render fills slot A from the item's signed byte +0x18, B from +0x1A and, in a three-slot build, C from
///         +0x19, each shifted left by 5 when it is not zero, else from the globals, and restores the globals after the
///         item (THPS2 SLUS_900.86 M3D.cpp:883-952; Spider-Man final 0x80076E00-0x80076F3C). Apocalypse and the THPS1
///         1999-1-4 prototype use the globals alone. Global A is set by trigger command 0xA6 and B by 0xA9; C has no
///         level command in a three-slot build and holds 0 while world items are drawn (findings C3, read for
///         Spider-Man final, THPS2 final and Spider-Man 2 rev1). A background layer is a new zero-filled item, so its
///         faces take the globals.
///     </para>
///     <para>
///         A global's level value is proven as for the parks: the AUTOEXEC nodes name their RESTART nodes in a prefix
///         of commands that only advance, each named node exists once and sets the global in such a prefix, and every
///         write of the global anywhere in the trigger agrees. A global the trigger never sets keeps its value from
///         before the level, which is named, not guessed.
///     </para>
/// </remarks>
internal sealed class PsxOrderingBias
{
    private const int SetFirst = 0xA6;
    private const int SetSecond = 0xA9;
    private readonly PsxOrderingBiasState _firstState;
    private readonly short _first;
    private readonly PsxOrderingBiasState _secondState;
    private readonly short _second;

    private PsxOrderingBias(PsxOrderingBiasState firstState, short first, PsxOrderingBiasState secondState,
        short second)
    {
        _firstState = firstState;
        _first = first;
        _secondState = secondState;
        _second = second;
    }

    /// <summary>A level whose trigger script was not read.</summary>
    internal static PsxOrderingBias Unread { get; } = new(PsxOrderingBiasState.StartCommandsNotRead, 0,
        PsxOrderingBiasState.StartCommandsNotRead, 0);

    /// <summary>Reads the two globals from a level's trigger script.</summary>
    /// <param name="trigger">The level's trigger script, or null when it was not read.</param>
    /// <returns>The level's globals, each proven, named as never set, or named as not proven.</returns>
    internal static PsxOrderingBias Read(TrgFile? trigger, bool forNgage = false)
    {
        if (trigger is null)
        {
            return Unread;
        }

        var (first, second) = ReadStartGlobals(trigger);
        if (forNgage)
        {
            // The port can execute either AUTOEXEC or AUTOEXEC2. The preview does not carry the running game mode
            // or the preceding level. Only use values proved by both boot paths.
            var (alternateFirst, alternateSecond) = ReadStartGlobals(trigger,
                PsxTrgBootScript.SelectBootNodes(trigger, twoPlayer: true));
            first = first == alternateFirst ? first : null;
            second = second == alternateSecond ? second : null;
        }
        var (firstState, firstValue) = Classify(trigger, SetFirst, first,
            forNgage ? PsxOrderingBiasState.GlobalNotProven : PsxOrderingBiasState.FirstGlobalZeroOrOne);
        var (secondState, secondValue) =
            Classify(trigger, SetSecond, second,
                forNgage ? PsxOrderingBiasState.GlobalNotProven : PsxOrderingBiasState.SecondGlobalCarried);
        return new PsxOrderingBias(firstState, firstValue, secondState, secondValue);
    }

    /// <summary>
    ///     The part of a face's bias the face and its item decide: no slot, a non-zero item byte, slot C without one,
    ///     or the level's global, which <see cref="Resolve" /> then gives.
    /// </summary>
    /// <param name="table">The build's ordering facts.</param>
    /// <param name="item">
    ///     The item record the engine reads the bytes from, or null when the runtime item of this placement was not
    ///     read. A background layer passes a zero-filled record.
    /// </param>
    /// <param name="faceFlags">The face's loaded flags.</param>
    /// <returns>The face's bias, possibly still <see cref="PsxOrderingBiasState.LevelGlobal" />.</returns>
    internal static PsxFaceBias ForFace(PsxOrderingTable table, PsxMeshObject? item, ushort faceFlags)
    {
        var slot = table.Slot(faceFlags);
        if (slot == PsxOrderingSlot.None)
        {
            return new PsxFaceBias(slot, PsxOrderingBiasState.Known, 0);
        }

        if (table.ItemBiasBytes)
        {
            if (item is null)
            {
                return new PsxFaceBias(slot, PsxOrderingBiasState.ItemNotRead, 0);
            }

            var itemByte = slot switch
            {
                PsxOrderingSlot.First => item.FirstDepthBias,
                PsxOrderingSlot.Second => item.SecondDepthBias,
                _ => item.ThirdDepthBias
            };
            if (itemByte != 0)
            {
                return new PsxFaceBias(slot, PsxOrderingBiasState.Known, (short)(itemByte << 5));
            }
        }

        // No level command sets slot C, and the skater list restores its own override.
        return slot == PsxOrderingSlot.Third
            ? new PsxFaceBias(slot, PsxOrderingBiasState.Known, 0)
            : new PsxFaceBias(slot, PsxOrderingBiasState.LevelGlobal, 0);
    }

    /// <summary>Gives a face waiting for the level's global the global's value, or why it is not known.</summary>
    /// <param name="bias">A bias from <see cref="ForFace" />.</param>
    /// <returns>The bias, unchanged unless it was <see cref="PsxOrderingBiasState.LevelGlobal" />.</returns>
    internal PsxFaceBias Resolve(PsxFaceBias bias)
    {
        if (bias.State != PsxOrderingBiasState.LevelGlobal)
        {
            return bias;
        }

        return bias.Slot == PsxOrderingSlot.Second
            ? bias with { State = _secondState, Units = _second }
            : bias with { State = _firstState, Units = _first };
    }

    /// <summary>
    ///     The values of globals A (0xA6) and B (0xA9) the level's start commands set, each null when not proven.
    ///     The park depth bias shares this proof.
    /// </summary>
    /// <param name="trigger">The level's trigger script.</param>
    /// <returns>The two values, or null for one not proven.</returns>
    internal static (short? First, short? Second) ReadStartGlobals(TrgFile trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return ReadStartGlobals(trigger, PsxTrgBootScript.SelectBootNodes(trigger, twoPlayer: false));
    }

    private static (short? First, short? Second) ReadStartGlobals(TrgFile trigger, IEnumerable<TrgNode> startups)
    {
        return StartNodeNames(trigger, startups) is { } startNames
            ? (ReadGlobal(trigger, startNames, SetFirst), ReadGlobal(trigger, startNames, SetSecond))
            : (null, null);
    }

    /// <summary>
    ///     The RESTART nodes the level starts at: those the AUTOEXEC nodes name in the prefix of commands that only
    ///     record their arguments and advance (0x8C or 0xB0), each name matching exactly one RESTART node. The ordering
    ///     globals and the sky's layer set share this proof.
    /// </summary>
    /// <param name="trigger">The level's trigger script.</param>
    /// <returns>The start node names, empty when no AUTOEXEC names one; null when the start is not proven.</returns>
    internal static IReadOnlySet<string>? StartNodeNames(TrgFile trigger)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        return StartNodeNames(trigger, PsxTrgBootScript.SelectBootNodes(trigger, twoPlayer: false));
    }

    private static IReadOnlySet<string>? StartNodeNames(TrgFile trigger, IEnumerable<TrgNode> startups)
    {
        var startNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var startup in startups)
        {
            if (startup.Commands is null) continue;
            var prefix = startup.Commands.TakeWhile(AdvancesToNextCommand).ToArray();
            if (startup.Commands.Skip(prefix.Length).Any(command => command.Opcode is 0x8C or 0xB0))
                return null;
            foreach (var command in prefix.Where(command => command.Opcode is 0x8C or 0xB0))
                startNames.Add((string)command.Args![0]);
        }
        return startNames.Any(name => trigger.Nodes.Count(node => node.TypeId == TrgNodeMetadata.TypeRestart &&
            string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)) != 1)
            ? null
            : startNames;
    }

    /// <summary>A proven value is known; a global no command sets is named by its carry rule; any other is not proven.</summary>
    private static (PsxOrderingBiasState State, short Value) Classify(TrgFile trigger, int opcode, short? proven,
        PsxOrderingBiasState neverSet)
    {
        if (proven is { } value)
        {
            return (PsxOrderingBiasState.Known, value);
        }

        var written = trigger.Nodes.Any(node => node.Commands?.Any(command => command.Opcode == opcode) == true);
        return (written ? PsxOrderingBiasState.GlobalNotProven : neverSet, 0);
    }

    // These original ExecuteCommandList handlers only consume the recorded arguments and
    // advance. Bound the initializer proof here: the decoder leaves conditional commands
    // such as IfPulseCount (0x94) and IfCareerFlag (0xCC) in the same flat list as writes.
    private static bool AdvancesToNextCommand(TrgCommand command) => command.Opcode switch
    {
        0x02 => command.Args is null || command.Args.All(value => value is string),
        0x68 => command.Args is [ushort, ushort, ushort],
        0x7E or 0x80 or 0x8C or 0x8E or 0xB0 or 0xB2 => command.Args is [string],
        0x93 or 0x9D or SetFirst or SetSecond => command.Args is [ushort],
        0xC8 => command.Args is [ushort, ushort],
        _ => false
    };

    private static short? ReadGlobal(TrgFile trigger, IReadOnlySet<string> startNames, int opcode)
    {
        if (startNames.Count == 0) return null;
        short? value = null;
        var initialized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in trigger.Nodes)
        {
            if (node.Commands is null) continue;
            foreach (var command in node.Commands)
            {
                if (command.Opcode != opcode) continue;
                // Both retail TRG interpreters load an unsigned halfword and store it into
                // the signed bias register. Conflicting writes need the active game state.
                if (command.Args is not [ushort word]) return null;
                var next = unchecked((short)word);
                if (value.HasValue && value.Value != next) return null;
                value = next;
            }
            if (node.TypeId == TrgNodeMetadata.TypeRestart && node.Name is { } name &&
                startNames.Contains(name) && node.Commands.TakeWhile(AdvancesToNextCommand)
                    .Any(command => command.Opcode == opcode))
                initialized.Add(name);
        }
        return startNames.All(initialized.Contains) ? value : null;
    }
}
