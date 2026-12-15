// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Saves;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>What a skater is made of: a choice, a colour and a placement for each of the editor's lists.</summary>
/// <remarks>The outfit rules change it while a model is built, so every model starts from its own copy.</remarks>
internal sealed class ThugSkaterAppearance
{
    private readonly Dictionary<uint, QbScriptParameters> _slots = [];

    /// <summary>Reads an appearance from a script or a save.</summary>
    internal ThugSkaterAppearance(IEnumerable<QbStructBuffer.Component> fields)
    {
        foreach (var field in fields)
        {
            if (field.Value is List<QbStructBuffer.Component> slot)
            {
                var values = new QbScriptParameters();
                values.Append(slot);
                _slots[field.NameChecksum] = values;
            }
            else
            {
                Fields.Append([field]);
            }
        }
    }

    /// <summary>Reads the skater a save holds.</summary>
    /// <param name="data">The save's data.</param>
    /// <returns>The skater with the save's graphic, or null when the save holds none.</returns>
    internal static ThugSkaterAppearance? TryRead(IReadOnlyList<QbStructBuffer.Component> data)
    {
        var fields = data;
        foreach (var step in new[] { "customskater", "custom", "appearance" })
        {
            if (fields.Value<List<QbStructBuffer.Component>>(step) is not { } inner)
            {
                return null;
            }

            fields = inner;
        }

        return new ThugSkaterAppearance(fields) { Graphic = CreatedGraphic.TryRead(data) };
    }

    /// <summary>What belongs to the whole skater, such as the body shape.</summary>
    internal QbScriptParameters Fields { get; } = new();

    /// <summary>The graphic its player made, or null for the one Underground 2 starts with.</summary>
    internal CreatedGraphic? Graphic { get; init; }

    internal QbScriptParameters? Slot(uint name) => _slots.GetValueOrDefault(name);

    internal void Clear(uint slot) => _slots.Remove(slot);

    internal void Set(uint slot, QbScriptParameters choice) => _slots[slot] = choice;
}
