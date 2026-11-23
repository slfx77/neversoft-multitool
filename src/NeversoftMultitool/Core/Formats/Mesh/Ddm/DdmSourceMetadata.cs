// SPDX-License-Identifier: 0BSD

using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>Retains original DDM declarations without interpreting draw flags, texture stages or placements.</summary>
internal static class DdmSourceMetadata
{
    internal static string Object(DdmObject source, CancellationToken token)
    {
        var bytes = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(bytes);
        writer.WriteStartObject();
        writer.WriteNumber("index", source.Index);
        writer.WriteNumber("checksum", source.Checksum);
        writer.WriteNumber("flags", source.Flags);
        WriteFloat(writer, "animSpeedX", source.AnimSpeedX);
        WriteFloat(writer, "animSpeedY", source.AnimSpeedY);
        WriteFloat(writer, "animRate", source.AnimRate);
        writer.WriteNumber("animParams", source.AnimParams);
        WriteVector(writer, "boundsCenter", source.BBoxCenterX, source.BBoxCenterY, source.BBoxCenterZ);
        WriteVector(writer, "boundsExtents", source.BBoxExtentX, source.BBoxExtentY, source.BBoxExtentZ);
        WriteFloat(writer, "sphereRadius", source.SphereRadius);
        writer.WriteNumber("vertexCount", source.Vertices.Count);
        writer.WriteNumber("indexCount", source.Indices.Length);
        writer.WriteNumber("materialCount", source.Materials.Count);
        writer.WriteStartArray("splits");
        foreach (var split in source.Splits)
        {
            token.ThrowIfCancellationRequested();
            writer.WriteStartObject();
            writer.WriteNumber("materialIndex", split.MaterialIndex);
            writer.WriteNumber("indexOffset", split.IndexOffset);
            writer.WriteNumber("indexCount", split.IndexCount);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(bytes.WrittenSpan);
    }

    internal static string Material(DdmMaterial source, int? image)
    {
        var bytes = new ArrayBufferWriter<byte>();
        using var writer = new Utf8JsonWriter(bytes);
        writer.WriteStartObject();
        writer.WriteString("textureName", source.TextureName);
        if (image is { } index) writer.WriteNumber("imageIndex", index);
        writer.WriteNumber("psxTextureIndex", source.PsxTextureIndex);
        writer.WriteNumber("flags", source.Flags);
        writer.WriteStartArray("diffuseRgba");
        writer.WriteNumberValue(source.DiffuseR);
        writer.WriteNumberValue(source.DiffuseG);
        writer.WriteNumberValue(source.DiffuseB);
        writer.WriteNumberValue(source.DiffuseA);
        writer.WriteEndArray();
        WriteFloat(writer, "emissive", source.Emissive);
        WriteFloat(writer, "specularLevel", source.SpecularLevel);
        WriteFloat(writer, "glossiness", source.Glossiness);
        writer.WriteEndObject();
        writer.Flush();
        return Encoding.UTF8.GetString(bytes.WrittenSpan);
    }

    private static void WriteVector(Utf8JsonWriter writer, string name, float x, float y, float z)
    {
        writer.WriteStartArray(name);
        WriteFloat(writer, x);
        WriteFloat(writer, y);
        WriteFloat(writer, z);
        writer.WriteEndArray();
    }

    private static void WriteFloat(Utf8JsonWriter writer, string name, float value)
    {
        writer.WritePropertyName(name);
        WriteFloat(writer, value);
    }

    private static void WriteFloat(Utf8JsonWriter writer, float value)
    {
        if (float.IsFinite(value)) writer.WriteNumberValue(value);
        else writer.WriteStringValue("0x" + BitConverter.SingleToUInt32Bits(value).ToString("X8", CultureInfo.InvariantCulture));
    }
}
