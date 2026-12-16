// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Runs the outfit rules, the scripts that options carry: a closed hood replaces long hair, for example.</summary>
/// <remarks>THUG source, Gfx/ModelAppearance.cpp, <c>CModelAppearance::CallMemberFunction</c>.</remarks>
internal sealed class ThugSkaterRules : IQbScriptHost
{
    private static readonly uint SetPart = QbChecksum.HashLower("SetPart");
    private static readonly uint ClearPart = QbChecksum.HashLower("ClearPart");
    private static readonly uint GetPart = QbChecksum.HashLower("GetPart");
    private static readonly uint GotPart = QbChecksum.HashLower("GotPart");
    private static readonly uint PartGotFlag = QbChecksum.HashLower("PartGotFlag");
    private static readonly uint GetOption = QbChecksum.HashLower("GetActualCASOptionStruct");
    private static readonly HashSet<uint> Questions = [GetPart, GotPart, PartGotFlag];

    private readonly ThugSkaterScripts _scripts;
    private readonly ThugSkaterAppearance _appearance;

    private ThugSkaterRules(ThugSkaterScripts scripts, ThugSkaterAppearance appearance)
    {
        _scripts = scripts;
        _appearance = appearance;
    }

    /// <summary>Runs the rules of every choice in the editor's order. An earlier rule can take a later choice away.</summary>
    internal static void Apply(ThugSkaterScripts scripts, ThugSkaterAppearance appearance)
    {
        var runner = new QbScriptRunner(new ThugSkaterRules(scripts, appearance));
        foreach (var slot in scripts.Slots)
        {
            if (scripts.Option(slot.Name("part"), appearance)?.Script("disqualify_script") is { } rule)
            {
                runner.Run(rule);
            }
        }
    }

    QbScriptBody? IQbScriptHost.Function(uint name) => _scripts.Function(name);

    // The rules name lists and options only to the commands below, which look them up themselves.
    Thps3ProQb.Value? IQbScriptHost.Global(uint name) => null;

    bool IQbScriptHost.Asks(uint name) => Questions.Contains(name);

    float IQbScriptHost.Draw() => throw new InvalidDataException("An outfit rule draws lots.");

    bool? IQbScriptHost.Perform(uint command, QbScriptParameters arguments, QbScriptParameters locals)
    {
        if (command == SetPart)
        {
            Set(arguments);
            return true;
        }

        if (command == ClearPart)
        {
            _appearance.Clear(arguments.Name("part"));
            return true;
        }

        if (command == GetPart)
        {
            if (_appearance.Slot(arguments.Name("part")) is not { } choice)
            {
                return false;
            }

            locals.Append(choice);
            return true;
        }

        if (command == GotPart)
        {
            return _scripts.Option(arguments.Name("part"), _appearance) is not null;
        }

        if (command == PartGotFlag)
        {
            return _scripts.Option(arguments.Name("part"), _appearance)?.Fields.Flags.Contains(arguments.Name("flag")) ?? false;
        }

        if (command == GetOption)
        {
            if (_scripts.Option(arguments.Name("part"), arguments.Name("desc_id")) is { } option)
            {
                locals.Append(option.Fields);
            }

            return false;
        }

        return null;
    }

    private void Set(QbScriptParameters arguments)
    {
        var choice = new QbScriptParameters();
        choice.Set("desc_id", arguments.Name("desc_id"));
        if (arguments.Value("use_default_hsv") is 0)
        {
            choice.Set("use_default_hsv", 0);
            foreach (var channel in new[] { "h", "s", "v" })
            {
                choice.Set(channel, arguments.Value(channel) ?? 0);
            }
        }

        _appearance.Set(arguments.Name("part"), choice);
    }
}
