using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Authors a tiny complete skin/material/raw-raster source independently of production plugin readers.</summary>
internal static class DffPs2SkinFixture
{
    /// <summary>Adds original-format surface properties and bounded plugins to the existing independent two-bone skin.</summary>
    internal static byte[] Dff(string? variant = null)
    {
        var result = Rewrite(SkinnedDffFixture.Build(), 0, variant);
        if (variant is "short-outer" or "short-outer-truncated" or "short-outer-extra")
        {
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), checked((uint)result.Length - 36));
            if (variant == "short-outer-truncated") { return result[..^1]; }
            if (variant == "short-outer-extra") { return [.. result, 0]; }
        }
        return result;
    }

    /// <summary>Changes only the observed flag in the ordinary admissible fixture, without any custom PS2 material program.</summary>
    internal static byte[] OrdinaryDffWithObservedHAnimFlag()
    {
        var result = SkinnedDffFixture.Build();
        var atomic = 12;
        while (BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(atomic)) != RwChunkReader.RW_ATOMIC)
        {
            atomic += 12 + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(atomic + 4)));
        }
        // Atomic envelope + the fixture's complete 28-byte struct chunk + extension envelope.
        AddBoneFlags(result.AsSpan(atomic + 12 + 28 + 12), 0x08);
        return result;
    }

    /// <summary>Rewrites known container envelopes while preserving the existing independent geometry, skin and palette bytes.</summary>
    private static byte[] Rewrite(ReadOnlySpan<byte> bytes, uint owner, string? variant)
    {
        var type = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        var size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(bytes[4..]));
        var payload = bytes.Slice(12, size).ToArray();
        if (type == RwChunkReader.RW_STRING && owner == RwChunkReader.RW_TEXTURE && variant == "suffixed-texture" &&
            payload.AsSpan().StartsWith("paint"u8))
        {
            return Chunk(type, writer => writer.Write("paint.ps2\0\0\0"u8));
        }
        if (type == RwChunkReader.RW_STRUCT && owner == RwChunkReader.RW_FRAME_LIST && variant == "source-root")
        {
            // One source frame, with the independently authored Z-up to Y-up basis stored as nine floats.
            float[] basis = [1, 0, 0, 0, 0, -1, 0, 1, 0];
            for (var index = 0; index < basis.Length; index++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(payload.AsSpan(4 + index * 4), basis[index]);
            }
            return Chunk(type, writer => writer.Write(payload));
        }
        if (type == RwChunkReader.RW_STRUCT && owner == RwChunkReader.RW_GEOMETRY)
        {
            return Chunk(type, writer =>
            {
                var header = payload[..16].ToArray();
                BinaryPrimitives.WriteUInt16LittleEndian(header, 0x75);
                writer.Write(header); writer.Write(1f); writer.Write(1f); writer.Write(1f);
                writer.Write(payload[16..]);
            });
        }
        if (type == RwChunkReader.RW_STRUCT && owner == RwChunkReader.RW_MATERIAL)
        {
            var body = payload.ToArray();
            BinaryPrimitives.WriteSingleLittleEndian(body.AsSpan(20), 1f);
            return Chunk(type, writer => writer.Write(body));
        }
        if (type == RwChunkReader.RW_EXTENSION)
        {
            if (owner == RwChunkReader.RW_FRAME_LIST)
            {
                return Chunk(type, writer =>
                {
                    var catalog = Chunk(0x108, fields =>
                    {
                        fields.Write(100); fields.Write(1); fields.Write(variant == "unknown-controller" ? 1 : 0);
                        fields.Write(1); fields.Write(1);
                        for (var channel = 1; channel <= 2; channel++)
                        {
                            fields.Write(8); fields.Write("default\0"u8); fields.Write(channel); fields.Write(2); fields.Write(1);
                            for (var key = 0; key < 2; key++)
                            {
                                fields.Write(0f); fields.Write(0f); fields.Write(0f);
                                if (channel == 2) { fields.Write(1f); }
                            }
                            fields.Write(0); fields.Write(1); fields.Write(0f);
                        }
                    });
                    writer.Write(catalog);
                    if (variant == "duplicate-controller") { writer.Write(catalog); }
                });
            }
            if (owner == RwChunkReader.RW_CLUMP)
            {
                return Chunk(type, writer =>
                {
                    writer.Write(Chunk(0x0294AF01, fields => { fields.Write(1u); fields.Write(0x2C9BCBAFu); }));
                    if (variant != "missing-controller-binding")
                    {
                        writer.Write(Chunk(0x108, fields => fields.Write(1u)));
                    }
                });
            }
            if (owner == RwChunkReader.RW_ATOMIC)
            {
                var extraBoneFlags = variant switch
                {
                    "hanim-observed" => 0x08,
                    "hanim-unknown04" => 0x0C,
                    "hanim-unknown10" => 0x18,
                    _ => 0
                };
                if (extraBoneFlags != 0)
                {
                    AddBoneFlags(payload, extraBoneFlags);
                }
                return Chunk(type, writer =>
                {
                    writer.Write(payload);
                    writer.Write(Chunk(0x120, fields => fields.Write(variant == "active-effect" ? 1u : 0u)));
                    var constructor = Chunk(0x0294AF01, fields =>
                    {
                        fields.Write(2u); fields.Write((byte)(variant == "active-atomic" ? 1 : 0));
                        fields.Write(new byte[40]); fields.Write((ushort)0);
                    });
                    writer.Write(constructor);
                    if (variant == "duplicate-atomic") { writer.Write(constructor); }
                });
            }
            if (owner == RwChunkReader.RW_TEXTURE)
            {
                return TextureExtension();
            }
            if (owner == RwChunkReader.RW_MATERIAL)
            {
                return Chunk(type, writer =>
                {
                    var plugin = Material(variant);
                    writer.Write(plugin);
                    if (variant == "duplicate-material")
                    {
                        writer.Write(plugin);
                    }
                });
            }
            if (owner == RwChunkReader.RW_GEOMETRY)
            {
                return Chunk(type, writer =>
                {
                    writer.Write(Geometry(variant));
                    writer.Write(Chunk(0x105, fields => fields.Write(variant == "unknown-morph" ? 1u : 0u)));
                    if (variant is "binmesh-reverse" or "binmesh-extra")
                    {
                        writer.Write(Chunk(0x50E, fields =>
                        {
                            fields.Write(1u); fields.Write(1u); fields.Write(4u);
                            fields.Write(4u); fields.Write(0u);
                            fields.Write(0u); fields.Write(variant == "binmesh-extra" ? 1u : 0u);
                            fields.Write(variant == "binmesh-extra" ? 2u : 1u); fields.Write(variant == "binmesh-extra" ? 0u : 2u);
                        }));
                    }
                });
            }
            return Chunk(type, writer => writer.Write(payload));
        }
        if (type is 0x10 or 0xE or 0xF or 0x1A or 8 or 7 or 6 or 0x14)
        {
            using var content = new MemoryStream();
            var offset = 0;
            while (offset < payload.Length)
            {
                var length = checked(12 + (int)BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(offset + 4)));
                content.Write(Rewrite(payload.AsSpan(offset, length), type, variant));
                offset += length;
            }
            return Chunk(type, writer => writer.Write(content.ToArray()));
        }
        return Chunk(type, writer => writer.Write(payload));
    }

    /// <summary>Changes literal flag words while preserving every original hierarchy bit and matrix byte.</summary>
    private static void AddBoneFlags(Span<byte> skinChunk, int extraFlags)
    {
        // 12-byte envelope, two counts, twenty bytes per vertex, then 76-byte records with flags at +8.
        var bones = BinaryPrimitives.ReadInt32LittleEndian(skinChunk[12..]);
        var vertices = BinaryPrimitives.ReadInt32LittleEndian(skinChunk[16..]);
        for (var bone = 0; bone < bones; bone++)
        {
            var flags = skinChunk.Slice(20 + vertices * 20 + bone * 76 + 8, 4);
            BinaryPrimitives.WriteInt32LittleEndian(flags, BinaryPrimitives.ReadInt32LittleEndian(flags) | extraFlags);
        }
    }

    /// <summary>Writes the complete variable AF01 serialization, including the unused second slot.</summary>
    private static byte[] Material(string? variant) => Chunk(0x0294AF01, writer =>
    {
        writer.Write(4000u); writer.Write(0u); writer.Write(0u); writer.Write(0u);
        writer.Write((byte)1);
        writer.Write((byte)1); writer.Write((byte)1); writer.Write((byte)(variant == "unknown-program" ? 4 : 0x18)); writer.Write((byte)1);
        writer.Write(uint.MaxValue); writer.Write(0xFF808080u); writer.Write(0xFF000000u); writer.Write(0xFF000000u);
        writer.Write(variant == "blend" ? 0x44UL : 0UL);
        writer.Write((byte)1); writer.Write((byte)0); writer.Write((byte)0);
        writer.Write(Texture(variant));
        writer.Write((byte)(variant == "animated-texture" ? 1 : 0));
        for (var index = 0; index < 8; index++)
        {
            writer.Write(index * 0.25f);
        }
        // Nonzero unused slot data must not be mistaken for an automatic second draw.
        writer.Write(0xABCDEF01u); writer.Write(0u); writer.Write(0u); writer.Write(0u);
        writer.Write(0x44UL); writer.Write((byte)0); writer.Write((byte)0);
    });

    /// <summary>Writes one complete version-six AF02, with a deliberately nonzero incoming-part mask.</summary>
    private static byte[] Geometry(string? variant) => Chunk(0x0294AF02, writer =>
    {
        writer.Write(variant == "unknown-af02" ? 7u : 6u);
        writer.Write(0u); writer.Write(0u); writer.Write((ushort)0);
        writer.Write((ushort)0); writer.Write((ushort)0);
        writer.Write(1u); writer.Write(0xFFFFFFFFu); writer.Write(0x1018u);
        writer.Write(2u); writer.Write(100u);
        if (variant != "truncated-af02")
        {
            writer.Write(200u);
        }
    });

    /// <summary>Writes the ordinary/pass texture declarations identically.</summary>
    private static byte[] Texture(string? variant) => Chunk(RwChunkReader.RW_TEXTURE, writer =>
    {
        writer.Write(Chunk(RwChunkReader.RW_STRUCT, value => value.Write(0x1102u)));
        writer.Write(Chunk(RwChunkReader.RW_STRING, value =>
            value.Write(variant == "suffixed-texture" ? "paint.ps2\0\0\0"u8 : "paint\0\0\0"u8)));
        writer.Write(Chunk(RwChunkReader.RW_STRING, value => value.Write(0u)));
        writer.Write(TextureExtension());
    });

    /// <summary>Writes the exact independently observed seven-word texture-owned declaration.</summary>
    private static byte[] TextureExtension() => Chunk(RwChunkReader.RW_EXTENSION, writer =>
        writer.Write(Chunk(0x0294AF01, value =>
        {
            value.Write(0x30303030u); value.Write(0x30303030u); value.Write(0x30303030u);
            value.Write(0u); value.Write(0u); value.Write(0u); value.Write(0u);
        })));

    /// <summary>Authors two direct RGB5A1 texels, exercising exact zero alpha and a set alpha bit with no PNG reversal.</summary>
    internal static byte[] Txd(bool mip = false, bool duplicate = false, bool rgba8 = false, bool aliases = false) => Chunk(RwChunkReader.RW_TEX_DICT, writer =>
    {
        writer.Write(Chunk(RwChunkReader.RW_STRUCT, value => { value.Write((ushort)(duplicate || aliases ? 2 : 1)); value.Write((ushort)0); }));
        var texture = NativeTexture(aliases ? "paint.ps2" : "paint", mip, rgba8);
        writer.Write(texture);
        if (duplicate) { writer.Write(texture); }
        if (aliases) { writer.Write(NativeTexture("paint", mip, rgba8)); }
        writer.Write(Chunk(RwChunkReader.RW_EXTENSION, static _ => { }));
    });

    /// <summary>Encodes one independently named source raster; RGBA8 intentionally contains only zero alpha.</summary>
    private static byte[] NativeTexture(string name, bool mip, bool rgba8) => Chunk(RwChunkReader.RW_TEX_NATIVE, value =>
        {
            value.Write(Chunk(RwChunkReader.RW_STRUCT, field => { field.Write("PS2\0"u8); field.Write(0x1102u); }));
            value.Write(Chunk(RwChunkReader.RW_STRING, field => field.Write(Encoding.ASCII.GetBytes(name + '\0'))));
            value.Write(Chunk(RwChunkReader.RW_STRING, field => field.Write(0u)));
            value.Write(Chunk(RwChunkReader.RW_STRUCT, raster =>
            {
                raster.Write(Chunk(RwChunkReader.RW_STRUCT, field =>
                {
                    field.Write(2); field.Write(1); field.Write(rgba8 ? 32 : 16); field.Write((ushort)(rgba8 ? 0x504 : 0x104)); field.Write((ushort)0);
                    field.Write((1UL << 34) | (1UL << 26) | (rgba8 ? 0 : 2UL << 20));
                    field.Write(0u); field.Write(mip ? 4u : 0u); field.Write(0UL); field.Write(0UL);
                    field.Write(rgba8 ? 8 : 4); field.Write(0); field.Write(rgba8 ? 8u : 4u); field.Write(0xFC0u);
                }));
                raster.Write(Chunk(RwChunkReader.RW_STRUCT, field =>
                {
                    if (rgba8) { field.Write(0x00117F80u); field.Write(0x00FF0201u); }
                    else { field.Write((ushort)0x001F); field.Write((ushort)0xFC00); }
                }));
            }));
            value.Write(Chunk(RwChunkReader.RW_EXTENSION, static _ => { }));
        });

    /// <summary>Writes an exact little-endian library310 chunk envelope.</summary>
    private static byte[] Chunk(uint type, Action<BinaryWriter> write)
    {
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, Encoding.UTF8, true))
        {
            write(writer);
        }
        using var output = new MemoryStream();
        using var header = new BinaryWriter(output, Encoding.UTF8, true);
        header.Write(type); header.Write(checked((uint)payload.Length)); header.Write(0x310u);
        header.Write(payload.ToArray());
        return output.ToArray();
    }
}
