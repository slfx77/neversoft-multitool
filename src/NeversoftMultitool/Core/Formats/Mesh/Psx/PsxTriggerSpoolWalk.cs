// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Walks a level trigger's command lists for <see cref="PsxTriggerTextureLibraries" />: the <c>0x7E</c> files
///     loaded ahead of every region a boot script names, and of every bank only a later node names.
/// </summary>
internal static class PsxTriggerSpoolWalk
{
    private const int SpoolInOpcode = 0x7E;
    private const int SpoolOutOpcode = 0x7F;
    private const int SpoolEnvironmentOpcode = 0x80;
    private const int SetObjectFileOpcode = 0x8E;

    /// <summary>
    ///     Walks the one-player boot script, then the two-player one when the
    ///     file has its own, and records for every region a script names
    ///     through <c>0x80</c>/<c>0x8E</c> the <c>0x7E</c> files loaded before
    ///     that region is loaded (or before it is named, when the script never
    ///     loads it). Then records for every bank only a later node names
    ///     through <c>0x8E</c> the files loaded when that node spools it.
    /// </summary>
    /// <returns>The trigger's boot-script ownership: region name to the files loaded before it.</returns>
    internal static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadSpools(TrgFile trigger)
    {
        var onePlayer = PsxTrgBootScript.SelectBootNodes(trigger, false);
        var twoPlayer = PsxTrgBootScript.SelectBootNodes(trigger, true);
        var scripts = twoPlayer.SequenceEqual(onePlayer)
            ? new[] { onePlayer }
            : new[] { onePlayer, twoPlayer };

        var spooledBefore = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var script in scripts)
        {
            var commands = Commands(script);
            var ownedRegions = commands
                .Where(static command => command.Opcode is SpoolEnvironmentOpcode or SetObjectFileOpcode)
                .Select(CommandFileName)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase);
            foreach (var owned in ownedRegions)
            {
                var names = Names(spooledBefore, owned);
                foreach (var command in commands.Take(RegionStop(commands, owned)))
                {
                    if (command.Opcode == SpoolInOpcode
                        && CommandFileName(command) is { } name
                        && !name.Equals(owned, StringComparison.OrdinalIgnoreCase)
                        && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        names.Add(name);
                    }
                }
            }
        }

        AddLaterBanks(trigger, scripts, spooledBefore);
        return spooledBefore.ToDictionary(
            static pair => pair.Key,
            static pair => (IReadOnlyList<string>)pair.Value.ToArray(),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    ///     Records, for every bank a node outside the boot scripts names through
    ///     <c>0x8E</c> and no boot script names, the files loaded when that node
    ///     spools it: with a single boot script the files it left loaded, then
    ///     the node's own, less those the node spools out first.
    /// </summary>
    /// <param name="trigger">The parsed trigger.</param>
    /// <param name="scripts">Its distinct boot scripts.</param>
    /// <param name="spooledBefore">The boot scripts' regions, which this adds to.</param>
    private static void AddLaterBanks(TrgFile trigger, List<TrgNode>[] scripts,
        Dictionary<string, List<string>> spooledBefore)
    {
        var bootNodes = scripts.SelectMany(static script => script).ToHashSet();
        var bootRegions = spooledBefore.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var resident = new List<string>();
        if (scripts.Length == 1)
        {
            foreach (var command in Commands(scripts[0]))
            {
                Apply(resident, command);
            }
        }

        foreach (var node in trigger.Nodes)
        {
            if (bootNodes.Contains(node) || node.Commands is not { } commands)
            {
                continue;
            }

            var banks = commands
                .Where(static command => command.Opcode == SetObjectFileOpcode)
                .Select(CommandFileName)
                .OfType<string>()
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(bank => !bootRegions.Contains(bank));
            foreach (var bank in banks)
            {
                var loaded = new List<string>(resident);
                foreach (var command in commands.Take(RegionStop(commands, bank)))
                {
                    Apply(loaded, command);
                }

                var names = Names(spooledBefore, bank);
                foreach (var name in loaded)
                {
                    if (!name.Equals(bank, StringComparison.OrdinalIgnoreCase)
                        && !names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    {
                        names.Add(name);
                    }
                }
            }
        }
    }

    /// <summary>
    ///     Updates the files loaded, in load order, for one command: <c>0x7E</c> loads a file, <c>0x7F</c> drops it.
    /// </summary>
    private static void Apply(List<string> loaded, TrgCommand command)
    {
        if (CommandFileName(command) is not { } name)
        {
            return;
        }

        if (command.Opcode == SpoolInOpcode && !loaded.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            loaded.Add(name);
        }
        else if (command.Opcode == SpoolOutOpcode)
        {
            loaded.RemoveAll(item => item.Equals(name, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>Where a command list loads a region, or names it when it never loads it.</summary>
    private static int RegionStop(List<TrgCommand> commands, string region)
    {
        var stop = commands.FindIndex(command =>
            command.Opcode is SpoolInOpcode or SpoolEnvironmentOpcode
            && region.Equals(CommandFileName(command), StringComparison.OrdinalIgnoreCase));
        return stop >= 0
            ? stop
            : commands.FindIndex(command =>
                command.Opcode == SetObjectFileOpcode
                && region.Equals(CommandFileName(command), StringComparison.OrdinalIgnoreCase));
    }

    private static List<TrgCommand> Commands(List<TrgNode> script)
    {
        return script
            .Where(static node => node.Commands != null)
            .SelectMany(static node => node.Commands!)
            .ToList();
    }

    private static List<string> Names(Dictionary<string, List<string>> spooledBefore, string region)
    {
        if (!spooledBefore.TryGetValue(region, out var names))
        {
            names = [];
            spooledBefore[region] = names;
        }

        return names;
    }

    private static string? CommandFileName(TrgCommand command)
    {
        return command.Args is [string { Length: > 0 } name, ..] ? name : null;
    }
}
