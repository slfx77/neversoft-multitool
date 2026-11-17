using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Authors tiny original DFF geometry and explicit BinMesh packets without using the production topology decoder.</summary>
internal static class BinMeshDffFixture
{
    internal static readonly Vector3[] Positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY, new(1, 1, 0)];
    private static readonly uint[] MaterialColors = [0xFF302010, 0xFF605040];

    /// <summary>Encodes the little-endian source header and ordered material/index batches.</summary>
    /// <param name="flags">Original list or strip flags, including deliberately invalid test values.</param>
    /// <param name="batches">The independently specified material and index sequences.</param>
    /// <returns>The complete plugin payload, excluding its RenderWare chunk header.</returns>
    internal static byte[] Payload(uint flags, params (uint Material, uint[] Indices)[] batches)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(flags);
        writer.Write((uint)batches.Length);
        writer.Write(checked((uint)batches.Sum(batch => batch.Indices.Length)));
        foreach (var batch in batches)
        {
            writer.Write((uint)batch.Indices.Length);
            writer.Write(batch.Material);
            foreach (var index in batch.Indices)
            {
                writer.Write(index);
            }
        }
        return stream.ToArray();
    }

    /// <summary>Builds a complete static clump with independently authored triangles and two distinct opaque materials.</summary>
    /// <param name="triangles">The original geometry table, kept independent from the BinMesh declarations.</param>
    /// <param name="payloads">Original plugin payloads, each included without interpretation or repair.</param>
    /// <param name="separateExtensions">Whether duplicate plugins occupy distinct geometry extension chunks.</param>
    /// <param name="blendedMaterial">The original material slot requiring blending, or minus one for opaque surfaces.</param>
    /// <returns>A complete small source DFF.</returns>
    internal static byte[] Build(RwTriangle[] triangles, byte[][] payloads, bool separateExtensions = false, int blendedMaterial = -1)
        => Chunk(RwChunkReader.RW_CLUMP, clump =>
        {
            clump.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
            {
                writer.Write(1); writer.Write(0); writer.Write(0);
            }));
            clump.Write(Chunk(RwChunkReader.RW_FRAME_LIST, frames =>
            {
                frames.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(1);
                    for (var index = 0; index < 12; index++)
                    {
                        writer.Write(index is 0 or 4 or 8 ? 1f : 0f);
                    }
                    writer.Write(-1); writer.Write(0);
                }));
                frames.Write(Chunk(RwChunkReader.RW_EXTENSION, static _ => { }));
            }));
            clump.Write(Chunk(RwChunkReader.RW_GEOMETRY_LIST, list =>
            {
                list.Write(Chunk(RwChunkReader.RW_STRUCT, static writer => writer.Write(1)));
                list.Write(Chunk(RwChunkReader.RW_GEOMETRY, geometry =>
                {
                    geometry.Write(Chunk(RwChunkReader.RW_STRUCT, writer => WriteGeometry(writer, triangles)));
                    geometry.Write(Materials(blendedMaterial));
                    if (separateExtensions)
                    {
                        foreach (var payload in payloads)
                        {
                            geometry.Write(Extension(payload));
                        }
                    }
                    else
                    {
                        geometry.Write(Chunk(RwChunkReader.RW_EXTENSION, writer =>
                        {
                            foreach (var payload in payloads)
                            {
                                writer.Write(Chunk(0x050E, plugin => plugin.Write(payload)));
                            }
                        }));
                    }
                }));
            }));
            clump.Write(Chunk(RwChunkReader.RW_ATOMIC, atomic =>
            {
                atomic.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(0); writer.Write(0); writer.Write(5); writer.Write(0);
                }));
                atomic.Write(Chunk(RwChunkReader.RW_EXTENSION, static _ => { }));
            }));
            clump.Write(Chunk(RwChunkReader.RW_EXTENSION, static _ => { }));
        });

    /// <summary>Normalizes parsed source geometry through the application's actual compatibility writer.</summary>
    /// <param name="clump">The original parsed source and its retained admission evidence.</param>
    /// <returns>The same prepared document consumed by the native preview adapter.</returns>
    internal static ModelDocument Prepare(RwDffClump clump)
    {
        var document = new ModelDocument
        {
            Name = "binmesh",
            SourceKind = ModelSourceKind.RenderWareDff,
            PreserveVertexNormals = true,
            NativeSource = new RenderWareDffNativeSource(clump, null)
        };
        RwGeometryWriter.PopulateRwDff(document, clump, null);
        return document;
    }

    /// <summary>Adds one original plugin to the geometry's existing extension, retaining every existing chunk.</summary>
    /// <param name="original">The existing fixture with one geometry and its extension inside the geometry list.</param>
    /// <param name="payload">The independently authored plugin payload.</param>
    /// <returns>Fresh bytes with the four enclosing extents updated and all prior payload bytes preserved.</returns>
    internal static byte[] AddToGeometry(byte[] original, byte[] payload)
    {
        var list = FindChild(original, 0, RwChunkReader.RW_GEOMETRY_LIST);
        var geometry = FindChild(original, list, RwChunkReader.RW_GEOMETRY);
        var extension = FindChild(original, geometry, RwChunkReader.RW_EXTENSION);
        var insertion = extension + 12 + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(extension + 4)));
        var plugin = Chunk(0x050E, writer => writer.Write(payload));
        // A valid geometry has one extension; append its child instead of creating a duplicate extension.
        byte[] result = [.. original.AsSpan(0, insertion), .. plugin, .. original.AsSpan(insertion)];
        foreach (var offset in new[] { 0, list, geometry, extension })
        {
            var length = BinaryPrimitives.ReadUInt32LittleEndian(result.AsSpan(offset + 4));
            BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(offset + 4), checked(length + (uint)plugin.Length));
        }
        return result;
    }

    /// <summary>Finds a complete direct child in the known fixture envelope.</summary>
    /// <param name="data">The original fixture bytes.</param><param name="parent">The enclosing chunk offset.</param>
    /// <param name="type">The required direct child type.</param><returns>The child's header offset.</returns>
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
        throw new InvalidOperationException("The authored fixture is missing its required chunk.");
    }

    /// <summary>Writes independently specified triangle corners, a single morph target and complete normals.</summary>
    /// <param name="writer">The borrowed geometry-struct destination.</param><param name="triangles">Original triangle records.</param>
    private static void WriteGeometry(BinaryWriter writer, RwTriangle[] triangles)
    {
        writer.Write((ushort)0); writer.Write((ushort)0);
        writer.Write(triangles.Length); writer.Write(Positions.Length); writer.Write(1);
        foreach (var triangle in triangles)
        {
            writer.Write((ushort)triangle.V1); writer.Write((ushort)triangle.V0);
            writer.Write((ushort)triangle.MaterialIndex); writer.Write((ushort)triangle.V2);
        }
        WriteVector(writer, Vector3.Zero); writer.Write(2f); writer.Write(1); writer.Write(1);
        foreach (var position in Positions)
        {
            WriteVector(writer, position);
        }
        for (var index = 0; index < Positions.Length; index++)
        {
            WriteVector(writer, Vector3.UnitZ);
        }
    }

    /// <summary>Encodes two independent material slots whose differing colors make identity changes observable.</summary>
    /// <param name="blendedMaterial">The original material slot whose alpha requires the transparent renderer pass.</param>
    /// <returns>The complete material-list chunk.</returns>
    private static byte[] Materials(int blendedMaterial) => Chunk(RwChunkReader.RW_MATERIAL_LIST, list =>
    {
        list.Write(Chunk(RwChunkReader.RW_STRUCT, writer => { writer.Write(2); writer.Write(-1); writer.Write(-1); }));
        for (var index = 0; index < MaterialColors.Length; index++)
        {
            var rgba = MaterialColors[index];
            var blended = index == blendedMaterial;
            list.Write(Chunk(RwChunkReader.RW_MATERIAL, material =>
            {
                material.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(0); writer.Write(blended ? (rgba & 0x00FFFFFFu) | 0x80000000u : rgba);
                    writer.Write(0); writer.Write(0);
                    writer.Write(1f); writer.Write(0f); writer.Write(1f);
                }));
                material.Write(Chunk(RwChunkReader.RW_EXTENSION, static _ => { }));
            }));
        }
    });

    /// <summary>Wraps one payload in its original plugin and extension headers.</summary>
    /// <param name="payload">The complete source plugin bytes.</param><returns>A complete extension chunk.</returns>
    private static byte[] Extension(byte[] payload)
        => Chunk(RwChunkReader.RW_EXTENSION, writer => writer.Write(Chunk(0x050E, plugin => plugin.Write(payload))));

    /// <summary>Writes one little-endian RenderWare envelope around the explicitly authored payload.</summary>
    /// <param name="type">The original chunk type.</param><param name="write">The fixture payload writer.</param>
    /// <returns>A complete independent chunk.</returns>
    private static byte[] Chunk(uint type, Action<BinaryWriter> write)
    {
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true))
        {
            write(writer);
        }
        using var stream = new MemoryStream();
        using var output = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
        output.Write(type); output.Write(checked((uint)payload.Length)); output.Write(0x34000u);
        output.Write(payload.ToArray());
        return stream.ToArray();
    }

    /// <summary>Writes original vector components without changing axes or orientation.</summary>
    /// <param name="writer">The borrowed destination.</param><param name="value">The exact fixture vector.</param>
    private static void WriteVector(BinaryWriter writer, Vector3 value)
    {
        writer.Write(value.X); writer.Write(value.Y); writer.Write(value.Z);
    }
}
