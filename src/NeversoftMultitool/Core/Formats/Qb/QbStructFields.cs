// SPDX-License-Identifier: 0BSD

using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Looks up the fields of a decoded struct by name.</summary>
internal static class QbStructFields
{
    /// <summary>The value of the first field with the name, when it has the asked type.</summary>
    internal static T? Value<T>(this IReadOnlyList<QbStructBuffer.Component> fields, string name) where T : class =>
        fields.Find(name)?.Value as T;

    /// <summary>The integer of the first field with the name, or null.</summary>
    internal static int? Integer(this IReadOnlyList<QbStructBuffer.Component> fields, string name) =>
        fields.Find(name)?.Value as int?;

    /// <summary>The number of the first field with the name, whole or not, or null.</summary>
    internal static float? Number(this IReadOnlyList<QbStructBuffer.Component> fields, string name) =>
        fields.Find(name)?.Value switch
        {
            int whole => whole,
            float number => number,
            _ => null
        };

    /// <summary>The name held by the first field with the name, or null.</summary>
    internal static uint? Key(this IReadOnlyList<QbStructBuffer.Component> fields, string name) =>
        fields.Find(name)?.Value as uint?;

    /// <summary>Whether the struct holds the name as a flag, a name that has no field name of its own.</summary>
    internal static bool Flag(this IReadOnlyList<QbStructBuffer.Component> fields, string name)
    {
        var key = QbChecksum.HashLower(name);
        return fields.Any(field => field is { NameChecksum: 0, Value: uint value } && value == key);
    }

    /// <summary>The structs of a list field, or none when the field is absent.</summary>
    /// <exception cref="InvalidDataException">The field is present but is not a list of structs.</exception>
    internal static IReadOnlyList<IReadOnlyList<QbStructBuffer.Component>> Structs(
        this IReadOnlyList<QbStructBuffer.Component> fields, string name)
    {
        if (fields.Find(name) is not { } field)
        {
            return [];
        }

        return field.Value is QbStructBuffer.Array array
               && array.Elements.All(element => element is IReadOnlyList<QbStructBuffer.Component>)
            ? array.Elements.Cast<IReadOnlyList<QbStructBuffer.Component>>().ToArray()
            : throw new InvalidDataException($"'{name}' is not a list of structures.");
    }

    private static QbStructBuffer.Component? Find(this IReadOnlyList<QbStructBuffer.Component> fields, string name)
    {
        var key = QbChecksum.HashLower(name);
        return fields.FirstOrDefault(field => field.NameChecksum == key);
    }
}
