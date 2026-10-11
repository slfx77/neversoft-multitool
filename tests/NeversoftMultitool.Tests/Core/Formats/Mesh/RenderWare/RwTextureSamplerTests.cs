using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

/// <summary>Exercises original texture structs through the material parser, including inherited addressing and malformed bounds.</summary>
public sealed class RwTextureSamplerTests
{
    /// <summary>Complete words retain their filter, addressing, raw flags and mip origin without changing compatibility names.</summary>
    [Theory]
    [InlineData(0x00000101u, 1, 1, 1, false)]
    [InlineData(0x00003202u, 2, 2, 3, false)]
    [InlineData(0x00001303u, 3, 3, 1, true)]
    [InlineData(0x00002104u, 4, 1, 2, true)]
    [InlineData(0x00000205u, 5, 2, 2, true)]
    [InlineData(0x00003306u, 6, 3, 3, true)]
    [InlineData(0x00010101u, 1, 1, 1, false)]
    [InlineData(0x00013202u, 2, 2, 3, false)]
    [InlineData(0x00011303u, 3, 3, 1, false)]
    [InlineData(0x00012104u, 4, 1, 2, false)]
    [InlineData(0x00010205u, 5, 2, 2, false)]
    [InlineData(0x00013306u, 6, 3, 3, false)]
    public void CompleteDeclarationRetainsSourceValues(uint word, byte filter, byte u, byte v, bool generatesMips)
    {
        var bytes = MaterialList(word);
        var offset = 0;
        var material = Assert.Single(RwDffDataSections.ParseMaterialList(bytes, ref offset, bytes.Length, out var reason));
        Assert.Null(reason);
        Assert.Equal(bytes.Length, offset);
        Assert.Equal("original-texture", material.TextureName);
        Assert.Null(material.MaskName);
        var sampler = Assert.IsType<RwTextureSampler>(material.TextureSampler);
        Assert.Equal(word, sampler.RawWord);
        Assert.Equal(filter, sampler.FilterMode);
        Assert.Equal(u, sampler.AddressU);
        Assert.Equal(v, sampler.AddressV);
        Assert.Equal(generatesMips, sampler.RequestsGeneratedMipmaps);
    }

    /// <summary>Unknown filters, absent horizontal addressing, border and unknown flags keep their raw evidence on fallback.</summary>
    [Theory]
    [InlineData(0u)]
    [InlineData(0x00003100u)]
    [InlineData(0x00003107u)]
    [InlineData(0x00003001u)]
    [InlineData(0x00001401u)]
    [InlineData(0x00004101u)]
    [InlineData(0x00023101u)]
    [InlineData(uint.MaxValue)]
    public void UnsupportedDeclarationRetainsRawEvidence(uint word)
    {
        var bytes = MaterialList(word);
        var offset = 0;
        var material = Assert.Single(RwDffDataSections.ParseMaterialList(bytes, ref offset, bytes.Length, out var reason));
        Assert.Equal("original-texture", material.TextureName);
        Assert.Equal(word, Assert.IsType<RwTextureSampler>(material.TextureSampler).RawWord);
        Assert.Equal("DFF texture sampler values require the compatibility viewer.", reason);
    }

    /// <summary>Incomplete or extended sampler structs retain parsed names without inventing a complete word.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(8)]
    public void UnsupportedStructExtentDoesNotInventSampler(int size)
    {
        var bytes = MaterialList(0x00003301, size);
        var offset = 0;
        var material = Assert.Single(RwDffDataSections.ParseMaterialList(bytes, ref offset, bytes.Length, out var reason));
        Assert.Equal("original-texture", material.TextureName);
        Assert.Null(material.TextureSampler);
        Assert.Equal("The DFF texture sampler struct is not a complete four-byte declaration.", reason);
    }

    /// <summary>A huge sampler extent cannot wrap the offset or borrow subsequent string bytes as a declaration.</summary>
    [Fact]
    public void OutOfRangeStructDoesNotReadFollowingChildren()
    {
        var bytes = MaterialList(0x00003301);
        var texture = FindChunk(bytes, RwChunkReader.RW_TEXTURE);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(texture + 12 + 4), uint.MaxValue);
        var offset = 0;
        var material = Assert.Single(RwDffDataSections.ParseMaterialList(bytes, ref offset, bytes.Length, out var reason));
        Assert.Null(material.TextureSampler);
        Assert.Null(material.TextureName);
        Assert.Equal("An out-of-range DFF texture header retains the compatibility viewer.", reason);
    }

    /// <summary>A string extent outside the original texture boundary does not consume adjacent material content.</summary>
    [Fact]
    public void OutOfRangeNamePreservesSamplerWithoutCrossingTextureBoundary()
    {
        var bytes = MaterialList(0x00003301);
        var texture = FindChunk(bytes, RwChunkReader.RW_TEXTURE);
        var nameHeader = texture + 12 + 12 + sizeof(uint);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(nameHeader + 4), uint.MaxValue);
        var offset = 0;
        var material = Assert.Single(RwDffDataSections.ParseMaterialList(bytes, ref offset, bytes.Length, out var reason));
        Assert.Equal(0x00003301u, Assert.IsType<RwTextureSampler>(material.TextureSampler).RawWord);
        Assert.Null(material.TextureName);
        Assert.Equal("An out-of-range DFF texture name retains the compatibility viewer.", reason);
    }

    /// <summary>A missing mask record or unterminated name cannot be certified from neighboring texture children.</summary>
    [Theory]
    [InlineData(true, false, "An unobserved DFF texture mask retains the compatibility viewer.")]
    [InlineData(false, true, "An unterminated DFF texture name retains the compatibility viewer.")]
    public void IncompleteNamesRetainCompatibilityValues(bool omitMask, bool unterminatedName, string expectedReason)
    {
        var bytes = MaterialList(0x00003301, omitMask: omitMask, unterminatedName: unterminatedName);
        var offset = 0;
        var material = Assert.Single(RwDffDataSections.ParseMaterialList(bytes, ref offset, bytes.Length, out var reason));
        Assert.Equal("original-texture", material.TextureName);
        Assert.Null(material.MaskName);
        Assert.Equal(0x00003301u, Assert.IsType<RwTextureSampler>(material.TextureSampler).RawWord);
        Assert.Equal(expectedReason, reason);
    }

    /// <summary>A separate mask remains a distinct source declaration even when its sampler is otherwise supported.</summary>
    [Fact]
    public void SeparateMaskRetainsNameAndFallback()
    {
        var bytes = MaterialList(0x00003301, maskName: "original-mask");
        var offset = 0;
        var material = Assert.Single(RwDffDataSections.ParseMaterialList(bytes, ref offset, bytes.Length, out var reason));
        Assert.Equal("original-texture", material.TextureName);
        Assert.Equal("original-mask", material.MaskName);
        Assert.Equal(0x00003301u, Assert.IsType<RwTextureSampler>(material.TextureSampler).RawWord);
        Assert.Equal("A separate DFF texture mask retains the compatibility viewer.", reason);
    }

    /// <summary>Builds a bounded source material list with no reference aliases and one original texture declaration.</summary>
    private static byte[] MaterialList(uint word, int samplerSize = sizeof(uint), bool omitMask = false,
        bool unterminatedName = false, string maskName = "")
    {
        var samplerBytes = new byte[samplerSize];
        if (samplerSize >= sizeof(uint))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(samplerBytes, word);
        }
        var texture = Chunk(RwChunkReader.RW_TEXTURE, writer =>
        {
            writer.Write(Chunk(RwChunkReader.RW_STRUCT, payload => payload.Write(samplerBytes)));
            writer.Write(Chunk(RwChunkReader.RW_STRING, payload =>
                payload.Write(Encoding.ASCII.GetBytes(unterminatedName ? "original-texture" : "original-texture\0"))));
            if (!omitMask)
            {
                writer.Write(Chunk(RwChunkReader.RW_STRING, payload => payload.Write(Encoding.ASCII.GetBytes(maskName + '\0'))));
            }
            writer.Write(Chunk(RwChunkReader.RW_EXTENSION, _ => { }));
        });
        var material = Chunk(RwChunkReader.RW_MATERIAL, writer =>
        {
            writer.Write(Chunk(RwChunkReader.RW_STRUCT, payload =>
            {
                payload.Write(0u);
                payload.Write(uint.MaxValue);
                payload.Write(0u);
                payload.Write(1);
                payload.Write(1f);
                payload.Write(0f);
                payload.Write(1f);
            }));
            writer.Write(texture);
            writer.Write(Chunk(RwChunkReader.RW_EXTENSION, _ => { }));
        });
        using var stream = new MemoryStream();
        using var list = new BinaryWriter(stream, Encoding.UTF8, true);
        list.Write(Chunk(RwChunkReader.RW_STRUCT, payload => { payload.Write(1); payload.Write(-1); }));
        list.Write(material);
        list.Flush();
        return stream.ToArray();
    }

    /// <summary>Locates the sole synthetic texture header without scanning production inputs.</summary>
    private static int FindChunk(byte[] bytes, uint type)
    {
        for (var offset = 0; offset <= bytes.Length - 12; offset++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset)) == type)
            {
                return offset;
            }
        }
        throw new InvalidDataException("The fixture contains no texture chunk.");
    }

    /// <summary>Writes a complete little-endian RenderWare chunk with its original declared extent.</summary>
    private static byte[] Chunk(uint type, Action<BinaryWriter> write)
    {
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, Encoding.UTF8, true))
        {
            write(writer);
        }
        using var stream = new MemoryStream();
        using var result = new BinaryWriter(stream, Encoding.UTF8, true);
        result.Write(type);
        result.Write(checked((uint)payload.Length));
        result.Write(0x00000310u);
        result.Write(payload.GetBuffer(), 0, checked((int)payload.Length));
        result.Flush();
        return stream.ToArray();
    }
}
