// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.IO.Compression;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using Slfx77.Multitool.Core.IO;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the headerless DEFLATE wrapper used by retail Project 8's loose Xbox 360 skins.</summary>
internal static class P8XenDeflatedSkin
{
    private const int HeaderSize = 0x30;
    private const int MaxDecodedBytes = 32 * 1024 * 1024;

    internal static XbxScene? TryParse(string name, byte[] input, CancellationToken token = default)
    {
        if (!NextGenSceneFile.IsThawXenSkinFileName(name))
        {
            return null;
        }
        using var stream = new MemoryStream(input, writable: false);
        return TryParse(name, stream, token);
    }

    /// <summary>The borrowed cursor starts at the beginning of the complete original member.</summary>
    internal static XbxScene? TryParse(string name, Stream input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!NextGenSceneFile.IsThawXenSkinFileName(name) || input.Length is < 2 or > MaxDecodedBytes + 65536)
        {
            return null;
        }
        using var wrapper = new DeflateInput(input, input.Length);
        try
        {
            using var decoder = new DeflateStream(wrapper, CompressionMode.Decompress, leaveOpen: true);
            Span<byte> header = stackalloc byte[HeaderSize];
            if (decoder.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) != header.Length)
            {
                return null;
            }
            // The original first big-endian word excludes the fixed 0x30 bytes.
            var size = (long)BinaryPrimitives.ReadUInt32BigEndian(header) + HeaderSize;
            if (size > MaxDecodedBytes || header[0x20] != 3 || header[0x21] != 0x10 ||
                !NextGenSceneHeader.TryFindMarker(header, size, out _))
            {
                return null;
            }
            var data = new byte[(int)size];
            header.CopyTo(data);
            var offset = HeaderSize;
            while (offset < data.Length)
            {
                token.ThrowIfCancellationRequested();
                var count = decoder.Read(data.AsSpan(offset, Math.Min(65536, data.Length - offset)));
                if (count == 0)
                {
                    return null;
                }
                offset += count;
            }
            token.ThrowIfCancellationRequested();
            if (decoder.ReadByte() != -1 || wrapper.Remaining != 0)
            {
                return null;
            }
            var scene = NextGenSceneFile.ParseLaterXenSkin(name, data);
            token.ThrowIfCancellationRequested();
            // A draw-backed material proves the Xbox 360 v3 (0x134) table survived validation.
            return Array.Exists(scene.Materials, static material => material.NextGenXen is not null) ? scene : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException
                                       or OverflowException or IndexOutOfRangeException)
        {
            wrapper.ThrowIfSourceFailed(ex);
            return null;
        }
    }

    // DeflateStream can quietly finish on physical EOF and can read ahead past a member's end.
    // Deliver the last encoded byte separately so trailing data and an unterminated final block
    // are distinguishable even if the decoder already produced the entire declared skin.
    private sealed class DeflateInput(Stream source, long length) : SourceReadObservationStream(source)
    {
        internal long Remaining { get; private set; } = length;

        public override int Read(Span<byte> buffer)
        {
            if (Remaining == 0)
            {
                throw new InvalidDataException("The Project 8 skin DEFLATE stream is incomplete.");
            }
            var request = (int)Math.Min(buffer.Length, Remaining == 1 ? 1 : Remaining - 1);
            var count = base.Read(buffer[..request]);
            Remaining -= count;
            return count;
        }
    }
}
