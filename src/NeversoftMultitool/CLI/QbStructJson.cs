// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.CLI;

/// <summary>Writes a decoded struct as JSON: every field with its checksum, its name when known, its type and its value.</summary>
internal static class QbStructJson
{
    /// <summary>Writes the fields as an array property.</summary>
    /// <param name="writer">The writer, inside an object.</param>
    /// <param name="property">The property's name.</param>
    /// <param name="fields">The fields, in stored order.</param>
    /// <param name="leaveOut">A field whose value is written elsewhere; only its type and length are written here. Zero for none.</param>
    internal static void Write(Utf8JsonWriter writer, string property, IReadOnlyList<QbStructBuffer.Component> fields,
        uint leaveOut = 0)
    {
        writer.WritePropertyName(property);
        WriteFields(writer, fields, leaveOut);
    }

    /// <summary>A checksum as it is written in the project's reports.</summary>
    internal static string Hex(uint checksum) => "0x" + checksum.ToString("X8", CultureInfo.InvariantCulture);

    /// <summary>Writes a checksum property and, when the name is known, a second property with the name.</summary>
    /// <param name="writer">The writer, inside an object.</param>
    /// <param name="property">The checksum's property.</param>
    /// <param name="nameProperty">The name's property.</param>
    /// <param name="checksum">The checksum.</param>
    /// <param name="name">The name where the caller knows it, or null to look it up.</param>
    internal static void WriteKey(Utf8JsonWriter writer, string property, string nameProperty, uint checksum, string? name = null)
    {
        writer.WriteString(property, Hex(checksum));
        if ((name ?? QbChecksum.TryResolve(checksum)) is { } known)
        {
            writer.WriteString(nameProperty, known);
        }
    }

    /// <summary>Writes numbers as an array.</summary>
    internal static void WriteNumbers(Utf8JsonWriter writer, IEnumerable<float> numbers)
    {
        writer.WriteStartArray();
        foreach (var number in numbers)
        {
            WriteNumber(writer, number);
        }

        writer.WriteEndArray();
    }

    private static void WriteFields(Utf8JsonWriter writer, IReadOnlyList<QbStructBuffer.Component> fields, uint leaveOut)
    {
        writer.WriteStartArray();
        foreach (var field in fields)
        {
            writer.WriteStartObject();
            if (field.NameChecksum != 0)
            {
                WriteKey(writer, "key", "name", field.NameChecksum);
            }

            if (field.Value is QbStructBuffer.Array array)
            {
                writer.WriteString("type", "array");
                writer.WriteNumber("count", array.Elements.Count);
                if (leaveOut == 0 || field.NameChecksum != leaveOut)
                {
                    writer.WritePropertyName("value");
                    WriteValue(writer, array);
                }
            }
            else
            {
                writer.WriteString("type", TypeName(field.Value));
                writer.WritePropertyName("value");
                WriteValue(writer, field.Value);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static string TypeName(object? value) => value switch
    {
        int => "integer",
        float => "float",
        string => "string",
        uint => "name",
        float[] { Length: 2 } => "pair",
        float[] => "vector",
        _ => "structure"
    };

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case int number:
                writer.WriteNumberValue(number);
                break;
            case float number:
                WriteNumber(writer, number);
                break;
            case string text:
                writer.WriteStringValue(text);
                break;
            case uint key:
                writer.WriteStringValue(QbChecksum.TryResolve(key) ?? Hex(key));
                break;
            case float[] numbers:
                WriteNumbers(writer, numbers);
                break;
            case IReadOnlyList<QbStructBuffer.Component> fields:
                WriteFields(writer, fields, 0);
                break;
            case QbStructBuffer.Array array:
                writer.WriteStartArray();
                foreach (var element in array.Elements)
                {
                    WriteValue(writer, element);
                }

                writer.WriteEndArray();
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }

    private static void WriteNumber(Utf8JsonWriter writer, float number)
    {
        if (float.IsFinite(number))
        {
            writer.WriteNumberValue(number);
        }
        else
        {
            writer.WriteStringValue(number.ToString(CultureInfo.InvariantCulture));
        }
    }
}
