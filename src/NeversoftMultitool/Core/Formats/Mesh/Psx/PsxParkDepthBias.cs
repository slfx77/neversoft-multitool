// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Resolves the signed ordering-table displacement for a static retail park item.</summary>
internal sealed class PsxParkDepthBias
{
    private const int SetFirst = 0xA6;
    private const int SetSecond = 0xA9;
    private readonly bool _thps2;
    private readonly short? _first;
    private readonly short? _second;

    private PsxParkDepthBias(bool thps2, short? first, short? second)
    {
        _thps2 = thps2;
        _first = first;
        _second = second;
    }

    internal static PsxParkDepthBias? Create(ThpsPsxLevelCatalog.Entry? park, TrgFile? trigger)
    {
        if (park?.SourceExecutable is not (ThpsPsxLevelCatalog.Thps1ExecutableName or
            ThpsPsxLevelCatalog.Thps2ExecutableName)) return null;
        var thps2 = park.SourceExecutable == ThpsPsxLevelCatalog.Thps2ExecutableName;
        if (trigger is null || !string.Equals(Path.GetFileName(trigger.FileName), park.TriggerFile,
                StringComparison.OrdinalIgnoreCase))
            return new PsxParkDepthBias(thps2, null, null);

        var startups = trigger.Nodes.Where(node => node.TypeId == TrgNodeMetadata.TypeAutoexec).ToArray();
        var startNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var startup in startups)
        {
            if (startup.Commands is null) continue;
            var prefix = startup.Commands.TakeWhile(AdvancesToNextCommand).ToArray();
            if (startup.Commands.Skip(prefix.Length).Any(command => command.Opcode is 0x8C or 0xB0))
                return new PsxParkDepthBias(thps2, null, null);
            foreach (var command in prefix.Where(command => command.Opcode is 0x8C or 0xB0))
                startNames.Add((string)command.Args![0]);
        }
        if (startNames.Any(name => trigger.Nodes.Count(node => node.TypeId == TrgNodeMetadata.TypeRestart &&
                string.Equals(node.Name, name, StringComparison.OrdinalIgnoreCase)) != 1))
            return new PsxParkDepthBias(thps2, null, null);
        return new PsxParkDepthBias(thps2, ReadGlobal(trigger, startNames, SetFirst),
            ReadGlobal(trigger, startNames, SetSecond));
    }

    internal bool TryGetBias(PsxMeshObject item, ushort faceFlags, out int sourceUnits)
    {
        // THPS1 80087568 checks bit 13 first. THPS2 800965A0 selects a third slot
        // when both bits are set. Its global has no proven static level command.
        var bias = (faceFlags & 0x6000) switch
        {
            0 => 0,
            0x4000 => Resolve(item.SecondDepthBias, _second),
            0x6000 when _thps2 => Resolve(item.ThirdDepthBias, null),
            _ => Resolve(item.FirstDepthBias, _first)
        };
        sourceUnits = bias.GetValueOrDefault();
        return bias.HasValue;
    }

    private static int? Resolve(sbyte itemValue, short? global) => itemValue == 0 ? global : itemValue << 5;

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

    private static short? ReadGlobal(TrgFile trigger, HashSet<string> startNames, int opcode)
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
