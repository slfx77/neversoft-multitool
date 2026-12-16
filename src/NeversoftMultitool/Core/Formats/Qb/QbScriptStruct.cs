// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Turns a struct written in a script into the form a save stores it in, so one reader serves both.</summary>
internal static class QbScriptStruct
{
    /// <summary>Converts a struct with its nested structs and lists.</summary>
    /// <exception cref="InvalidDataException">A field holds something a save cannot store, such as an expression.</exception>
    internal static List<QbStructBuffer.Component> Read(Thps3ProQb.Value value)
    {
        var fields = new List<QbStructBuffer.Component>();
        foreach (var (key, data) in value.Fields())
        {
            if (data is { Kind: QbTokenType.KeywordScript })
            {
                // An inline script belongs to the struct but is no value of it.
                continue;
            }

            // A save stores a flag as a name in a field that has no name itself.
            fields.Add(data is { } stored
                ? new QbStructBuffer.Component
                {
                    NameChecksum = key.Key,
                    Value = Convert(stored),
                    IsNameValue = stored.Kind == QbTokenType.Name
                }
                : new QbStructBuffer.Component { Value = key.Key, IsNameValue = true });
        }

        foreach (var unnamed in value.Unnamed())
        {
            if (unnamed.Kind == QbTokenType.StartStruct)
            {
                // The game has no structs without a name: the fields go to the struct around it.
                fields.AddRange(Read(unnamed));
            }
            else if (unnamed.Kind != QbTokenType.KeywordScript)
            {
                fields.Add(new QbStructBuffer.Component { Value = Convert(unnamed) });
            }
        }

        return fields;
    }

    /// <summary>Converts one value.</summary>
    internal static object Convert(Thps3ProQb.Value value) => value.Kind switch
    {
        QbTokenType.Integer => value.Integer,
        QbTokenType.Float => value.Number,
        QbTokenType.String or QbTokenType.LocalString => value.Text,
        QbTokenType.Name => value.Key,
        QbTokenType.Pair => new[] { value.Pair.X, value.Pair.Y },
        QbTokenType.Vector => new[] { value.Vector.X, value.Vector.Y, value.Vector.Z },
        QbTokenType.StartStruct => Read(value),
        QbTokenType.StartArray => new QbStructBuffer.Array { Elements = [.. value.Elements().Select(Convert)] },
        _ => throw value.Source.Bad($"A save cannot hold a '{value.Kind}' value.")
    };
}
