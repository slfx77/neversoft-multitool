using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Supplies tiny independently encoded DFF/TXD inputs and observable borrowed companion reads.</summary>
internal sealed class DffThumbnailCompanionFixture : AssetSource, IDisposable
{
    internal byte[] Primary { get; init; } = BuildDff();
    internal string Name { get; init; } = "sample.dff";
    internal Func<string, IReadOnlyList<string>, IReadOnlyList<string>?, byte[]?>? Search { get; set; }
    internal List<string> Reads { get; } = [];
    internal bool Disposed { get; private set; }

    /// <inheritdoc />
    public override string DisplayName => Name;
    /// <inheritdoc />
    public override string EntryName => Name;

    /// <summary>Returns the original primary array, recording exactly one request per call.</summary>
    /// <returns>The borrowed immutable fixture bytes.</returns>
    public override byte[] ReadBytes()
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Reads.Add("primary");
        return Primary;
    }

    /// <summary>Records and delegates one ordered search without copying the selected payload.</summary>
    /// <param name="stem">Requested source stem.</param>
    /// <param name="extensions">Original ordered suffix choices.</param>
    /// <param name="subdirs">Original ordered directories, including null semantics.</param>
    /// <returns>The selected original array or null.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Reads.Add(stem);
        return Search?.Invoke(stem, extensions, subdirs);
    }

    /// <summary>Rejects unexpected exact-name reads from the DFF route.</summary>
    /// <param name="nameWithExtension">Unexpected basename.</param>
    /// <returns>No payload.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension) => throw new NotSupportedException();

    /// <summary>Rejects existence probes that cannot provide same-read content identity.</summary>
    /// <param name="nameWithExtension">Unexpected basename.</param>
    /// <returns>No existence result.</returns>
    public override bool CompanionExists(string nameWithExtension) => throw new NotSupportedException();

    /// <summary>Marks caller-owned source retirement; observers must never invoke this.</summary>
    public void Dispose() => Disposed = true;

    /// <summary>Encodes a single static triangle with complete source UVs and a non-mip linear sampler.</summary>
    /// <returns>A complete little-endian RenderWare clump with one textured material.</returns>
    internal static byte[] BuildDff() => Chunk(RwChunkReader.RW_CLUMP, clump =>
    {
        clump.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
        {
            writer.Write(1);
            writer.Write(0);
            writer.Write(0);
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
                writer.Write(-1);
                writer.Write(0);
            }));
            frames.Write(EmptyExtension());
        }));
        clump.Write(Chunk(RwChunkReader.RW_GEOMETRY_LIST, geometries =>
        {
            geometries.Write(Chunk(RwChunkReader.RW_STRUCT, writer => writer.Write(1)));
            geometries.Write(Chunk(RwChunkReader.RW_GEOMETRY, geometry =>
            {
                geometry.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write((ushort)4); // Textured; one complete UV set, no prelighting.
                    writer.Write((ushort)1);
                    writer.Write(1); // Triangle count.
                    writer.Write(3); // Vertex count.
                    writer.Write(1); // Single morph target.
                    writer.Write(0f); writer.Write(0f);
                    writer.Write(1f); writer.Write(0f);
                    writer.Write(0f); writer.Write(1f);
                    writer.Write((ushort)1); writer.Write((ushort)0);
                    writer.Write((ushort)0); writer.Write((ushort)2);
                    writer.Write(0f); writer.Write(0f); writer.Write(0f); writer.Write(2f);
                    writer.Write(1); writer.Write(1); // Original positions and normals.
                    writer.Write(0f); writer.Write(0f); writer.Write(0f);
                    writer.Write(1f); writer.Write(0f); writer.Write(0f);
                    writer.Write(0f); writer.Write(1f); writer.Write(0f);
                    for (var index = 0; index < 3; index++)
                    {
                        writer.Write(0f); writer.Write(0f); writer.Write(1f);
                    }
                }));
                geometry.Write(Chunk(RwChunkReader.RW_MATERIAL_LIST, materials =>
                {
                    materials.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                    {
                        writer.Write(1); writer.Write(-1);
                    }));
                    materials.Write(Chunk(RwChunkReader.RW_MATERIAL, material =>
                    {
                        material.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                        {
                            writer.Write(0); writer.Write(uint.MaxValue); writer.Write(0); writer.Write(1);
                            writer.Write(1f); writer.Write(0f); writer.Write(1f);
                        }));
                        material.Write(Chunk(RwChunkReader.RW_TEXTURE, texture =>
                        {
                            texture.Write(Chunk(RwChunkReader.RW_STRUCT, writer => writer.Write(0x1102u)));
                            texture.Write(Chunk(RwChunkReader.RW_STRING, writer => writer.Write("paint\0\0\0"u8)));
                            texture.Write(Chunk(RwChunkReader.RW_STRING, writer => writer.Write(0u)));
                            texture.Write(EmptyExtension());
                        }));
                        material.Write(EmptyExtension());
                    }));
                }));
                geometry.Write(EmptyExtension());
            }));
        }));
        clump.Write(Chunk(RwChunkReader.RW_ATOMIC, atomic =>
        {
            atomic.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
            {
                writer.Write(0); writer.Write(0); writer.Write(4); writer.Write(0);
            }));
            atomic.Write(EmptyExtension());
        }));
        clump.Write(EmptyExtension());
    });

    /// <summary>Encodes a one-pixel, uncompressed PS2 native texture dictionary without production writers.</summary>
    /// <param name="red">Red channel, useful for same-length content changes.</param>
    /// <returns>A dictionary containing paint with RGBA channels red, 34, 51, 255 after PS2 alpha expansion.</returns>
    internal static byte[] BuildTxd(byte red = 17) => Chunk(RwChunkReader.RW_TEX_DICT, dictionary =>
    {
        dictionary.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
        {
            writer.Write((ushort)1); writer.Write((ushort)6);
        }));
        dictionary.Write(Chunk(RwChunkReader.RW_TEX_NATIVE, texture =>
        {
            texture.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
            {
                writer.Write("PS2\0"u8); writer.Write(0x1102u);
            }));
            texture.Write(Chunk(RwChunkReader.RW_STRING, writer => writer.Write("paint\0\0\0"u8)));
            texture.Write(Chunk(RwChunkReader.RW_STRING, writer => writer.Write(0u)));
            texture.Write(Chunk(RwChunkReader.RW_STRUCT, raster =>
            {
                raster.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(1); writer.Write(1); writer.Write(32);
                    writer.Write((ushort)0x0500); writer.Write((ushort)0);
                    writer.Write(0UL); writer.Write(0UL); writer.Write(0UL); writer.Write(0UL);
                    writer.Write(4); writer.Write(0); writer.Write(0UL);
                }));
                raster.Write(Chunk(RwChunkReader.RW_STRUCT, writer =>
                {
                    writer.Write(red); writer.Write((byte)34); writer.Write((byte)51); writer.Write((byte)128);
                }));
            }));
            texture.Write(EmptyExtension());
        }));
        dictionary.Write(EmptyExtension());
    });

    /// <summary>Uses the real in-memory archive reader with a tiny explicit entry table, avoiding an archive encoder.</summary>
    /// <param name="items">Ordered entry occurrences and their independently supplied payloads.</param>
    /// <returns>A caller-owned PAK filesystem whose payload closure retains its small input array.</returns>
    internal static BufferArchiveFileSystem CreateArchive(params (string Name, string Directory, byte[] Bytes)[] items)
    {
        using var content = new MemoryStream();
        content.WriteByte(0); // Ensure the first selected entry has a nonzero stored offset.
        var entries = new List<ArchiveEntry>();
        foreach (var item in items)
        {
            entries.Add(new ArchiveEntry
            {
                Name = item.Name, Directory = item.Directory, Offset = content.Position, Size = item.Bytes.Length
            });
            content.Write(item.Bytes);
        }
        var bytes = content.ToArray();
        return new BufferArchiveFileSystem(bytes, "outer.pre::models.pak", "fixture.pre", ArchiveAssetType.Pak,
            1, entries, null, () => bytes, null, null);
    }

    /// <summary>Encodes an empty extension chunk required by strict source-envelope admission.</summary>
    /// <returns>A twelve-byte extension header.</returns>
    private static byte[] EmptyExtension() => Chunk(RwChunkReader.RW_EXTENSION, static _ =>
    {
        // An authored empty extension has a header and deliberately no payload.
    });

    /// <summary>Encodes one declared RenderWare chunk using the same explicit version for every fixture envelope.</summary>
    /// <param name="type">Chunk tag.</param>
    /// <param name="write">Writes the independently authored payload.</param>
    /// <returns>Complete header and payload bytes.</returns>
    private static byte[] Chunk(uint type, Action<BinaryWriter> write)
    {
        using var payload = new MemoryStream();
        using (var writer = new BinaryWriter(payload, Encoding.UTF8, leaveOpen: true))
        {
            write(writer);
        }
        using var output = new MemoryStream();
        using (var writer = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(type); writer.Write(checked((uint)payload.Length)); writer.Write(0x34000u);
            writer.Write(payload.GetBuffer().AsSpan(0, checked((int)payload.Length)));
        }
        return output.ToArray();
    }
}
