// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Looks into the values of a running script. A name can stand for a value that the scripts define elsewhere.</summary>
/// <param name="globals">Finds such a value, or returns null.</param>
internal sealed class QbScriptValues(Func<uint, Thps3ProQb.Value?> globals)
{
    /// <summary>The fields of a structure, or null when the value is none.</summary>
    internal QbScriptParameters? Fields(object? value)
    {
        switch (value)
        {
            case QbScriptParameters fields:
                return fields;
            case List<QbStructBuffer.Component> components:
                return Collect(components);
            case uint name when globals(name) is { Kind: QbTokenType.StartStruct } structure:
                return Collect(QbScriptStruct.Read(structure));
            default:
                return null;
        }
    }

    /// <summary>The items of a list, or null when the value is none.</summary>
    internal IReadOnlyList<object?>? Items(object? value) => value switch
    {
        QbStructBuffer.Array list => list.Elements,
        uint name when globals(name) is { Kind: QbTokenType.StartArray } list =>
            (QbScriptStruct.Convert(list) as QbStructBuffer.Array)?.Elements,
        _ => null
    };

    /// <summary>The number or the text a name stands for, or the name.</summary>
    internal object Plain(uint name)
    {
        var value = globals(name);
        return value is { Kind: not (QbTokenType.StartStruct or QbTokenType.StartArray or QbTokenType.Name) } plain
            ? QbScriptStruct.Convert(plain)
            : name;
    }

    private QbScriptParameters Collect(List<QbStructBuffer.Component> components)
    {
        var fields = new QbScriptParameters();
        foreach (var component in components)
        {
            if (component is { NameChecksum: 0, Value: uint name } && Fields(name) is { } shared)
            {
                fields.Append(shared);
            }
            else
            {
                fields.Append([component]);
            }
        }

        return fields;
    }
}
