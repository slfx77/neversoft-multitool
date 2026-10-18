using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Adds an independently encoded two-bone skin to the existing complete DFF/texture fixture.</summary>
internal static class SkinnedDffFixture
{
    private static readonly byte[] Png = CreatePng();
    private static readonly byte[] JointSlots = [0, 1, 0, 0, 0, 1, 0, 0, 0, 1, 0, 0];
    private static readonly float[] Weights = [.75f, .25f, 0, 0, .25f, .75f, 0, 0, .5f, .5f, 0, 0];
    internal static readonly Matrix4x4 FirstBind = new(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 2, -3, 4, 1);
    internal static readonly Matrix4x4 SecondBind = Matrix4x4.CreateTranslation(3, 2, -1) * FirstBind;

    /// <summary>Retains all original fixture chunks, replacing only the atomic extension with source skin declarations.</summary>
    /// <param name="variant">An optional malformed, duplicate or unknown-plugin source declaration.</param>
    /// <returns>A complete tiny DFF independent of the production parser/writer.</returns>
    internal static byte[] Build(string? variant = null)
    {
        var original = DffThumbnailCompanionFixture.BuildDff();
        var atomicOffset = 12;
        while (BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(atomicOffset)) != RwChunkReader.RW_ATOMIC)
        {
            atomicOffset += 12 + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(atomicOffset + 4)));
        }
        var oldLength = 12 + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(atomicOffset + 4)));
        var skin = Chunk(0x116, writer => WriteSkin(writer, variant));
        var unknown = Chunk(0x98765432, static writer => writer.Write(123u));
        var extension = Chunk(RwChunkReader.RW_EXTENSION, writer =>
        {
            if (variant == "unknown-before")
            {
                writer.Write(unknown);
            }
            writer.Write(skin);
            if (variant == "duplicate")
            {
                writer.Write(skin);
            }
            if (variant == "unknown-after")
            {
                writer.Write(unknown);
            }
        });
        var atomic = Chunk(RwChunkReader.RW_ATOMIC, writer =>
        {
            writer.Write(original.AsSpan(atomicOffset + 12, 28)); // Existing complete atomic struct chunk.
            writer.Write(extension);
        });
        using var stream = new MemoryStream();
        stream.Write(original.AsSpan(0, atomicOffset));
        stream.Write(atomic);
        stream.Write(original.AsSpan(atomicOffset + oldLength));
        var result = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), checked((uint)(result.Length - 12)));
        return result;
    }

    /// <summary>Runs the same source normalization used by production, supplying one exact prepared texture.</summary>
    internal static ModelDocument Prepare(byte[] bytes, bool preserveNormals = false)
        => Prepare(RwDffFile.Parse(bytes), preserveNormals);

    /// <summary>Normalizes an original skin domain with a document-owned PNG, without repairing source geometry.</summary>
    /// <param name="clump">The caller's original parsed skin domain, retained without cloning or repair.</param>
    /// <param name="preserveNormals">Whether source hard-edge normals bypass smoothing.</param>
    /// <returns>A prepared document whose texture and native resolver share one per-document owned copy of the PNG bytes.</returns>
    internal static ModelDocument Prepare(RwDffClump clump, bool preserveNormals = false)
    {
        var png = Png.ToArray();
        var document = new ModelDocument
        {
            Name = "skin", SourceKind = ModelSourceKind.RenderWareDff, PreserveVertexNormals = preserveNormals,
            NativeSource = new RenderWareDffNativeSource(clump, _ => png)
        };
        RwGeometryWriter.PopulateRwDff(document, clump, _ => png);
        return document;
    }

    /// <summary>Encodes ordered original slots and padded RwMatrix inverse binds with deliberately nonaffine padding words.</summary>
    private static void WriteSkin(BinaryWriter writer, string? variant)
    {
        writer.Write(2); writer.Write(3);
        if (variant == "truncated")
        {
            return;
        }
        writer.Write(JointSlots);
        foreach (var weight in Weights)
        {
            writer.Write(weight);
        }
        Matrix4x4.Invert(FirstBind, out var firstInverse);
        Matrix4x4.Invert(SecondBind, out var secondInverse);
        WriteBone(writer, 100, 0, 0, variant == "singular" ? new Matrix4x4() : firstInverse);
        WriteBone(writer, 200, 1, 1, secondInverse);
        if (variant == "extended")
        {
            writer.Write(0u);
        }
    }

    /// <summary>Writes the twelve semantic matrix floats and four source flags/padding words without treating them as affine coefficients.</summary>
    private static void WriteBone(BinaryWriter writer, int id, int index, int flags, Matrix4x4 inverse)
    {
        writer.Write(id); writer.Write(index); writer.Write(flags);
        writer.Write(inverse.M11); writer.Write(inverse.M12); writer.Write(inverse.M13); writer.Write(0x00020003u);
        writer.Write(inverse.M21); writer.Write(inverse.M22); writer.Write(inverse.M23); writer.Write(0xBAADF00Du);
        writer.Write(inverse.M31); writer.Write(inverse.M32); writer.Write(inverse.M33); writer.Write(0xBAADF00Du);
        writer.Write(inverse.M41); writer.Write(inverse.M42); writer.Write(inverse.M43); writer.Write(0xBAADF00Du);
    }

    /// <summary>Encodes a complete little-endian chunk without calling the production parser.</summary>
    private static byte[] Chunk(uint type, Action<BinaryWriter> write)
    {
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, Encoding.UTF8, true))
        {
            write(writer);
        }
        using var stream = new MemoryStream();
        using var output = new BinaryWriter(stream, Encoding.UTF8, true);
        output.Write(type); output.Write(checked((uint)payload.Length)); output.Write(0x310u);
        output.Write(payload.ToArray());
        return stream.ToArray();
    }

    /// <summary>Supplies a real one-pixel PNG to the existing material preparation path.</summary>
    private static byte[] CreatePng()
    {
        using var image = new Image<Rgba32>(1, 1, new Rgba32(23, 45, 67, 255));
        using var stream = new MemoryStream();
        image.SaveAsPng(stream);
        return stream.ToArray();
    }
}
