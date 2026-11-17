using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Text;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Reads the known variable-length PS2 material serialization without changing legacy alpha observation.</summary>
internal static partial class RwNeversoftMaterialPayload
{
    /// <summary>Reads a complete known material-owned AF01 payload, refusing unimplemented animation tables.</summary>
    /// <param name="payload">Borrowed bytes bounded by the material plugin's own chunk.</param>
    /// <param name="libraryId">The original RW chunk library identifier; only0x310 is established here.</param>
    /// <param name="material">An independent value snapshot only on complete success.</param>
    /// <param name="reason">An explicit structural refusal, or null.</param>
    /// <param name="token">Cancels each slot and nested declaration before publication.</param>
    /// <returns>Whether the complete known serialization was retained; this is not shader admission.</returns>
    /// <remarks>The original reader129870 reads16 header bytes, a presence byte, four pass-header bytes,
    /// two variable slots, then an optional animation table. Runtime80-byte slot stride is not a file stride.
    /// Work and allocation are O(payload length), capped at4096 bytes; no source bytes or stream are retained.</remarks>
    internal static bool TryReadNative(ReadOnlySpan<byte> payload, uint libraryId,
        [NotNullWhen(true)] out RwNeversoftMaterialData? material, out string? reason,
        CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        material = null;
        reason = null;
        if (libraryId != 0x310 || payload.Length > 4096)
        {
            reason = "Unsupported Neversoft material library or payload extent.";
            return false;
        }
        try
        {
            var source = new NativeMaterialCursor(payload);
            var h0 = source.Word();
            var h1 = source.Word();
            var h2 = source.Word();
            var h3 = source.Word();
            if (source.Byte() != 1)
            {
                throw new InvalidDataException("Neversoft material has no supported complete pass object.");
            }
            var p0 = source.Byte();
            var p1 = source.Byte();
            var p2 = source.Byte();
            var p3 = source.Byte();
            var slot0 = ReadNativePass(ref source, token);
            var slot1 = ReadNativePass(ref source, token);
            if (source.Byte() != 0 || !source.Empty)
            {
                throw new InvalidDataException("Neversoft material animation tables or trailing fields are unsupported.");
            }
            token.ThrowIfCancellationRequested();
            material = new RwNeversoftMaterialData(h0, h1, h2, h3, p0, p1, p2, p3, slot0, slot1);
            return true;
        }
        catch (InvalidDataException error)
        {
            reason = error.Message;
            return false;
        }
    }

    /// <summary>Reads one variable slot and leaves native activity/flags admission to the selected pipeline.</summary>
    private static RwNeversoftMaterialPass ReadNativePass(ref NativeMaterialCursor source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var c0 = source.Word();
        var c1 = source.Word();
        var c2 = source.Word();
        var c3 = source.Word();
        var alpha = source.LongWord();
        var present = source.Byte();
        RwNeversoftPassTexture? texture = null;
        if (present == 1)
        {
            var flags0 = source.Byte();
            var flags1 = source.Byte();
            var declaration = new NativeMaterialCursor(source.Chunk(RwChunkReader.RW_TEXTURE));
            var samplerBytes = declaration.Chunk(RwChunkReader.RW_STRUCT);
            if (samplerBytes.Length != sizeof(uint))
            {
                throw new InvalidDataException("Unsupported Neversoft pass texture sampler extent.");
            }
            var sampler = new RwTextureSampler(BinaryPrimitives.ReadUInt32LittleEndian(samplerBytes));
            var name = ReadNativeName(declaration.Chunk(RwChunkReader.RW_STRING));
            var mask = ReadNativeName(declaration.Chunk(RwChunkReader.RW_STRING));
            var extension = new NativeMaterialCursor(declaration.Chunk(RwChunkReader.RW_EXTENSION));
            RwNeversoftTextureWords? plugin = null;
            if (!extension.Empty)
            {
                var words = new NativeMaterialCursor(extension.Chunk(RwChunkReader.RW_NS_MATERIAL_PLG));
                plugin = new RwNeversoftTextureWords(words.Word(), words.Word(), words.Word(), words.Word(),
                    words.Word(), words.Word(), words.Word());
                if (!words.Empty || !extension.Empty)
                {
                    throw new InvalidDataException("Unsupported Neversoft texture plugin extent or duplicates.");
                }
            }
            if (!declaration.Empty)
            {
                throw new InvalidDataException("Unsupported Neversoft pass texture children.");
            }
            var animation = source.Byte();
            var parameters0 = source.Vector();
            var parameters1 = source.Vector();
            texture = new RwNeversoftPassTexture(flags0, flags1, name, mask, sampler, plugin,
                animation, parameters0, parameters1);
        }
        else if (present != 0)
        {
            throw new InvalidDataException("Unsupported Neversoft pass texture presence marker.");
        }
        token.ThrowIfCancellationRequested();
        return new RwNeversoftMaterialPass(c0, c1, c2, c3, alpha, texture);
    }

    /// <summary>Reads a bounded ASCII source name with explicit zero padding, never another chunk's bytes.</summary>
    private static string ReadNativeName(ReadOnlySpan<byte> bytes)
    {
        var zero = bytes.IndexOf((byte)0);
        if (zero < 0 || bytes.Length > 1024 || bytes[..zero].ContainsAnyExceptInRange((byte)1, (byte)127) ||
            bytes[zero..].ContainsAnyExcept((byte)0))
        {
            throw new InvalidDataException("Unsupported Neversoft pass texture name encoding or termination.");
        }
        return Encoding.ASCII.GetString(bytes[..zero]);
    }

    /// <summary>Bounds each original scalar/chunk read to its own borrowed payload without allocations.</summary>
    private ref struct NativeMaterialCursor(ReadOnlySpan<byte> source)
    {
        private ReadOnlySpan<byte> _remaining = source;

        /// <summary>Gets whether the exact declared payload was consumed.</summary>
        internal readonly bool Empty => _remaining.IsEmpty;

        /// <summary>Consumes one bounded field without retaining its bytes.</summary>
        private ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > _remaining.Length)
            {
                throw new InvalidDataException("Truncated Neversoft material declaration.");
            }
            var value = _remaining[..count];
            _remaining = _remaining[count..];
            return value;
        }

        /// <summary>Reads one original byte.</summary>
        internal byte Byte() => Take(1)[0];
        /// <summary>Reads one little-endian word.</summary>
        internal uint Word() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
        /// <summary>Reads all64 bits of one little-endian register.</summary>
        internal ulong LongWord() => BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
        /// <summary>Reads four original floats without normalization or semantic defaults.</summary>
        internal Vector4 Vector() => new(BitConverter.UInt32BitsToSingle(Word()), BitConverter.UInt32BitsToSingle(Word()),
            BitConverter.UInt32BitsToSingle(Word()), BitConverter.UInt32BitsToSingle(Word()));

        /// <summary>Consumes one exact known-library child and returns only its declared payload.</summary>
        internal ReadOnlySpan<byte> Chunk(uint expectedType)
        {
            var type = Word();
            var size = Word();
            var library = Word();
            if (type != expectedType || library != 0x310 || size > int.MaxValue)
            {
                throw new InvalidDataException("Unsupported Neversoft material child type, library or extent.");
            }
            return Take((int)size);
        }
    }
}
