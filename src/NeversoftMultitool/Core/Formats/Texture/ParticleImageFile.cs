using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture.NextGen;
using NeversoftMultitool.Core.Formats.Texture.Ngc;
using NeversoftMultitool.Core.Formats.Texture.Ps2;
using NeversoftMultitool.Core.Formats.Texture.Psp;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Reads particle images stored in the platform's existing single-image layout.</summary>
internal static class ParticleImageFile
{
    private static readonly string[] Suffixes = [".pimg", ".pimg.ps2", ".pimg.ngc", ".pimg.xen"];

    internal static bool IsCandidateFileName(string path) => OrdinalFileName.HasAnySuffix(path, Suffixes);

    internal static Ps2TexResult ParseInput(Stream input, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        cancellationToken.ThrowIfCancellationRequested();

        var limit = StandardImageFile.MaximumEncodedBytes;
        byte[] data;
        if (input.CanSeek)
        {
            var length = input.Length - input.Position;
            if (length < 0 || length > limit)
            {
                return Ps2TexResult.Fail("Particle image exceeds the 64 MiB encoded-size limit.");
            }

            data = new byte[(int)length];
            const int blockSize = 64 * 1024;
            for (var offset = 0; offset < data.Length; offset += blockSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                input.ReadExactly(data.AsSpan(offset, Math.Min(blockSize, data.Length - offset)));
            }
        }
        else
        {
            using var buffer = new MemoryStream();
            Span<byte> block = stackalloc byte[4096];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remaining = limit - (int)buffer.Length;
                var read = input.Read(block[..Math.Min(block.Length, remaining + 1)]);
                if (read == 0)
                {
                    break;
                }

                if (read > remaining)
                {
                    return Ps2TexResult.Fail("Particle image exceeds the 64 MiB encoded-size limit.");
                }

                buffer.Write(block[..read]);
            }

            data = buffer.ToArray();
        }

        cancellationToken.ThrowIfCancellationRequested();
        var result = Parse(data);
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }

    private static Ps2TexResult Parse(byte[] data)
    {
        if (PspImgFile.IsPspImg(data))
        {
            return PspImgFile.Parse(data);
        }

        if (Ps2TexFile.IsThawImg(data))
        {
            return Ps2TexFile.Parse(data);
        }

        if (ThawImgFile.IsThawImg(data))
        {
            return ThawImgFile.Parse(data);
        }

        if (NgcTexFile.IsBareRecord(data))
        {
            return NgcTexFile.Parse(data);
        }

        if (data.Length >= sizeof(uint) && BinaryPrimitives.ReadUInt32BigEndian(data) == XenImgFile.ThawMagic)
        {
            return XenImgFile.Parse(data);
        }

        return Ps2TexResult.Fail("Unrecognized particle image header.");
    }
}
