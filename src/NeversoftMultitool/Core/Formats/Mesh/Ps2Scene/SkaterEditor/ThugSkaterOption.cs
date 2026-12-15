// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>One choice in one of the skater editor's lists, such as a shirt.</summary>
/// <param name="source">Where the scripts define it.</param>
/// <param name="fields">Its fields.</param>
internal sealed class ThugSkaterOption(Thps3ProQb.Value source, QbScriptParameters fields)
{
    internal string? Text(string name) => fields.Value(name) as string;

    internal uint? Name(string name) => fields.Value(name) as uint?;

    internal int? Integer(string name) => fields.Value(name) as int?;

    internal float? Number(string name) => fields.Value(name) switch
    {
        float number => number,
        int number => number,
        _ => null
    };

    internal QbScriptParameters Fields => fields;

    /// <summary>The script the option carries under a name, or null.</summary>
    internal QbScriptBody? Script(string name)
    {
        var key = QbChecksum.HashLower(name);
        foreach (var (found, commands) in source.InlineScripts())
        {
            if (found == key)
            {
                return source.Source.Lines(commands);
            }
        }

        return null;
    }
}
