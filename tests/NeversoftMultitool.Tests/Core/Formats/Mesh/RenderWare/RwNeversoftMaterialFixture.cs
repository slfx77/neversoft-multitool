using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Authors independent material chunks and minimal BSP/DFF envelopes with explicit malformed boundaries.</summary>
internal static class RwNeversoftMaterialFixture
{
    /// <summary>Writes arbitrary raw alpha bytes at the original offsets without interpreting them.</summary>
    /// <param name="alpha">Raw byte at offset 37.</param><param name="fix">Raw byte at offset 41.</param>
    /// <param name="length">The exact authored payload length.</param><returns>The independent source bytes.</returns>
    internal static byte[] Payload(byte alpha, byte fix, int length = 44)
    {
        var result = Enumerable.Repeat((byte)0xCD, length).ToArray();
        if (length > 37)
        {
            result[37] = alpha;
        }
        if (length > 41)
        {
            result[41] = fix;
        }
        return result;
    }

    /// <summary>Frames an original plugin, optionally declaring a size different from its physical payload.</summary>
    /// <param name="payload">The exact physical plugin bytes.</param><param name="declaredSize">Optional malformed declared extent.</param>
    /// <param name="type">The original plugin identity.</param><returns>A complete header and its authored bytes.</returns>
    internal static byte[] Plugin(byte[] payload, uint? declaredSize = null, uint type = RwChunkReader.RW_NS_MATERIAL_PLG)
        => Chunk(type, payload, declaredSize);

    /// <summary>Frames one material-owned extension without interpreting its children.</summary>
    /// <param name="plugins">Already framed plugin bytes in source order.</param><param name="declaredSize">Optional malformed extension extent.</param>
    /// <returns>The independent extension bytes.</returns>
    internal static byte[] Extension(byte[] plugins, uint? declaredSize = null)
        => Chunk(RwChunkReader.RW_EXTENSION, plugins, declaredSize);

    /// <summary>Authors complete retained color, texture flag and surface factors followed by exact caller-supplied children.</summary>
    /// <param name="children">Original material children in source order.</param><param name="textured">The original texture flag.</param>
    /// <param name="earlierRefusal">Adds an unrelated trailing struct word while retaining every original factor.</param>
    /// <param name="alpha">The original material color alpha, independent of the plugin register bytes.</param>
    /// <returns>A material chunk with its true physical extent.</returns>
    internal static byte[] Material(byte[] children, bool textured = false, bool earlierRefusal = false, byte alpha = 0xAB)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0); writer.Write(((uint)alpha << 24) | 0x00563412u); writer.Write(0); writer.Write(textured ? 1 : 0);
            writer.Write(0.25f); writer.Write(0.5f); writer.Write(0.75f);
            if (earlierRefusal)
            {
                writer.Write(0u);
            }
        }
        return Chunk(RwChunkReader.RW_MATERIAL, [.. Chunk(RwChunkReader.RW_STRUCT, stream.ToArray()), .. children]);
    }

    /// <summary>Creates complete source names and sampling metadata, optionally placing an unrelated same-ID plugin in the texture.</summary>
    /// <param name="texturePlugin">An already framed plugin owned by the texture rather than the material.</param>
    /// <returns>A complete original texture chunk.</returns>
    internal static byte[] Texture(byte[]? texturePlugin = null)
    {
        byte[] sampler = [1, 0x11, 0, 0];
        return Chunk(RwChunkReader.RW_TEXTURE,
        [
            .. Chunk(RwChunkReader.RW_STRUCT, sampler),
            .. Chunk(RwChunkReader.RW_STRING, "paint\0\0\0"u8.ToArray()),
            .. Chunk(RwChunkReader.RW_STRING, "mask\0\0\0\0"u8.ToArray()),
            .. Extension(texturePlugin ?? [])
        ]);
    }

    /// <summary>Parses the actual BSP material path through a complete minimal World.</summary>
    /// <param name="material">The independently authored material chunk.</param><param name="followingBytes">Physical bytes outside that material.</param>
    /// <param name="listTrim">Physical trailing bytes excluded only from the declared material-list boundary.</param>
    /// <returns>The original material parsed from the world envelope.</returns>
    internal static RwMaterial ParseBsp(byte[] material, byte[]? followingBytes = null, int listTrim = 0)
    {
        var list = MaterialList(material, followingBytes);
        var world = Chunk(RwChunkReader.RW_WORLD,
            [.. Chunk(RwChunkReader.RW_STRUCT, new byte[52]), .. Chunk(RwChunkReader.RW_MATERIAL_LIST, list, checked((uint)(list.Length - listTrim)))]);
        return Assert.Single(RwBspFile.Parse(world).Materials);
    }

    /// <summary>Parses one matched or unmatched source draw with an independently authored RW material table.</summary>
    internal static RwBspWorld ParseBspDraw(bool matchingBatch, bool alias, bool missingTextureName, byte passFlags = 0)
    {
        var programBytes = new byte[72]; // Includes the final "no animation table" byte after both slots.
        programBytes[16] = 1;
        programBytes[19] = passFlags;
        var program = Plugin(programBytes);
        BinaryPrimitives.WriteUInt32LittleEndian(program.AsSpan(8), 0x310);
        var texture = missingTextureName ? Chunk(RwChunkReader.RW_TEXTURE, Chunk(RwChunkReader.RW_STRUCT, [1, 0x11, 0, 0])) : [];
        var material = Material([.. texture, .. Extension(program)], textured: missingTextureName);
        // The optional second index aliases slot zero and has no additional material chunk.
        byte[] slots = alias ? [2, 0, 0, 0, 255, 255, 255, 255, 0, 0, 0, 0] : [1, 0, 0, 0, 255, 255, 255, 255];
        var table = Chunk(RwChunkReader.RW_MATERIAL_LIST, [.. Chunk(RwChunkReader.RW_STRUCT, slots), .. material]);

        var sector = new byte[88];
        BinaryPrimitives.WriteInt32LittleEndian(sector.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(sector.AsSpan(8), 3);
        BinaryPrimitives.WriteSingleLittleEndian(sector.AsSpan(56), 1); // Vertex 1 = unit X.
        BinaryPrimitives.WriteSingleLittleEndian(sector.AsSpan(72), 1); // Vertex 2 = unit Y.
        BinaryPrimitives.WriteUInt16LittleEndian(sector.AsSpan(84), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(sector.AsSpan(86), 2);
        var batch = new byte[32]; // One triangle list with one batch, 3 indices and material 0.
        BinaryPrimitives.WriteInt32LittleEndian(batch.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(batch.AsSpan(8), 3);
        BinaryPrimitives.WriteInt32LittleEndian(batch.AsSpan(12), 3);
        BinaryPrimitives.WriteInt32LittleEndian(batch.AsSpan(24), matchingBatch ? 1 : 0);
        BinaryPrimitives.WriteInt32LittleEndian(batch.AsSpan(28), 2);
        var atomic = Chunk(RwChunkReader.RW_ATOMIC_SECTION,
            [.. Chunk(RwChunkReader.RW_STRUCT, sector), .. Extension(Plugin(batch, type: RwBinMeshParser.PluginId))]);
        var world = new byte[52];
        BinaryPrimitives.WriteInt32LittleEndian(world.AsSpan(28), 1);
        BinaryPrimitives.WriteInt32LittleEndian(world.AsSpan(32), 3);
        BinaryPrimitives.WriteInt32LittleEndian(world.AsSpan(40), 1);
        return RwBspFile.Parse(Chunk(RwChunkReader.RW_WORLD, [.. Chunk(RwChunkReader.RW_STRUCT, world), .. table, .. atomic]));
    }

    /// <summary>Parses the actual DFF material-list path while preserving its independently observed native refusal.</summary>
    /// <param name="material">The independently authored material chunk.</param><param name="followingBytes">Physical bytes outside that material.</param>
    /// <param name="listTrim">Physical trailing bytes excluded only from the enclosing material-list boundary.</param>
    /// <returns>The retained material and native-admission reason.</returns>
    internal static (RwMaterial Material, string? Reason) ParseDff(byte[] material, byte[]? followingBytes = null, int listTrim = 0)
    {
        var list = MaterialList(material, followingBytes);
        var offset = 0;
        var materials = RwDffDataSections.ParseMaterialList(list, ref offset, list.Length - listTrim, out var reason);
        return (Assert.Single(materials), reason);
    }

    /// <summary>Places the material in a complete existing geometry fixture, optionally appending an atomic-owned plugin.</summary>
    /// <param name="material">The independently authored material chunk.</param><param name="atomicPlugin">An unrelated atomic-owned plugin.</param>
    /// <returns>A complete source clump for end-to-end ownership checks.</returns>
    internal static RwDffClump ParseClump(byte[] material, byte[]? atomicPlugin = null)
    {
        var original = BinMeshDffFixture.Build([new RwTriangle(0, 1, 2, 0)], []);
        var geometries = FindChild(original, 0, RwChunkReader.RW_GEOMETRY_LIST);
        var geometry = FindChild(original, geometries, RwChunkReader.RW_GEOMETRY);
        var list = FindChild(original, geometry, RwChunkReader.RW_MATERIAL_LIST);
        var result = Replace(original, list, Chunk(RwChunkReader.RW_MATERIAL_LIST, MaterialList(material)), [0, geometries, geometry]);
        if (atomicPlugin is not null)
        {
            var atomic = FindChild(result, 0, RwChunkReader.RW_ATOMIC);
            var extension = FindChild(result, atomic, RwChunkReader.RW_EXTENSION);
            result = Replace(result, extension, Extension(atomicPlugin), [0, atomic]);
        }
        return RwDffFile.Parse(result);
    }

    /// <summary>Authors opaque, binary-alpha or fractional-alpha source pixels for the existing texture classifier.</summary>
    /// <param name="secondAlpha">The second pixel's exact alpha; the first remains opaque.</param>
    /// <returns>A complete independently encoded two-pixel PNG.</returns>
    internal static byte[] Png(byte secondAlpha)
    {
        using var image = new Image<Rgba32>(2, 1, new Rgba32(10, 20, 30, 255));
        image[1, 0] = new Rgba32(40, 50, 60, secondAlpha);
        using var encoded = new MemoryStream();
        image.SaveAsPng(encoded);
        return encoded.ToArray();
    }

    /// <summary>Encodes one original material occurrence without references or repeated slots.</summary>
    /// <param name="material">Its complete chunk.</param><param name="followingBytes">Opaque physical bytes after the material boundary.</param>
    /// <returns>The material-list payload, excluding its header.</returns>
    private static byte[] MaterialList(byte[] material, byte[]? followingBytes = null)
        => [.. Chunk(RwChunkReader.RW_STRUCT, [1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF]), .. material, .. (followingBytes ?? [])];

    /// <summary>Writes a source header while retaining a deliberately different declared payload extent when requested.</summary>
    /// <param name="type">Original chunk type.</param><param name="payload">Actual bytes.</param>
    /// <param name="declaredSize">Optional declared size.</param><returns>The original header plus physical bytes.</returns>
    private static byte[] Chunk(uint type, byte[] payload, uint? declaredSize = null)
    {
        var result = new byte[12 + payload.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result, type);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), declaredSize ?? (uint)payload.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(8), 0x34000);
        payload.CopyTo(result, 12);
        return result;
    }

    /// <summary>Finds a known complete child of the existing small fixture.</summary>
    /// <param name="data">Complete fixture bytes.</param><param name="parent">Enclosing header offset.</param>
    /// <param name="type">Required child type.</param><returns>The original child header offset.</returns>
    private static int FindChild(byte[] data, int parent, uint type)
    {
        var end = parent + 12 + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(parent + 4)));
        var offset = parent + 12;
        while (offset < end)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset)) == type)
            {
                return offset;
            }
            offset += 12 + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4)));
        }
        throw new InvalidOperationException("The fixture is missing its required child.");
    }

    /// <summary>Replaces one whole fixture child and updates only its enclosing declared sizes.</summary>
    /// <param name="data">Original fixture.</param><param name="offset">Replaced child header.</param>
    /// <param name="replacement">Complete new child.</param><param name="parents">Enclosing header offsets before the child.</param>
    /// <returns>A new complete fixture with no other source bytes changed.</returns>
    private static byte[] Replace(byte[] data, int offset, byte[] replacement, int[] parents)
    {
        var length = 12 + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset + 4)));
        byte[] result = [.. data.AsSpan(0, offset), .. replacement, .. data.AsSpan(offset + length)];
        foreach (var parent in parents)
        {
            var previous = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(parent + 4));
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(parent + 4), checked((uint)(previous + (long)replacement.Length - length)));
        }
        return result;
    }
}
