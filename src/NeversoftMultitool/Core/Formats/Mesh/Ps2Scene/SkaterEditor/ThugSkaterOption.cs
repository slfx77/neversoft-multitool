// SPDX-License-Identifier: 0BSD

using System.Globalization;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>One choice in one of the skater editor's lists, such as a shirt.</summary>
/// <param name="source">Where the scripts define it.</param>
/// <param name="fields">Its fields.</param>
internal sealed class ThugSkaterOption(Thps3ProQb.Value source, QbScriptParameters fields)
{
    private const int MostMeshes = 5;
    private const int MostPictures = 7;

    /// <summary>The model files of the choice, as the scripts spell them.</summary>
    internal IEnumerable<string> Meshes =>
        Numbered("mesh", MostMeshes).Select(Text).OfType<string>().Where(mesh => mesh.Length > 0);

    /// <summary>The pictures the choice puts in the place of others.</summary>
    /// <remarks>The target is the part whose picture is replaced, or null for the choice's own part.</remarks>
    internal IEnumerable<(uint? Target, string Old, string New)> Pictures
    {
        get
        {
            foreach (var (old, with, target) in Numbered("replace", MostPictures).Zip(Numbered("with", MostPictures),
                         Numbered("in", MostPictures)))
            {
                if (Text(old) is { } replaced && Text(with) is { } picture)
                {
                    yield return (Name(target), replaced, picture);
                }
            }
        }
    }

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

    // The scripts number the fields from the second one on.
    private static IEnumerable<string> Numbered(string name, int count) =>
        Enumerable.Range(0, count).Select(i => i == 0 ? name : name + i.ToString(CultureInfo.InvariantCulture));
}
