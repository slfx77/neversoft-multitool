using System.Buffers.Binary;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Authors only a bounded two-member JAMDAT stream with an independently fixed 17-byte table.</summary>
internal static class JamdatArchiveFixture
{
    /// <summary>The two-member table's independent payload start: eight header bytes, count byte four and two offsets.</summary>
    internal const int HeaderLength = 17;

    /// <summary>Encodes exactly two nonempty members containing bytes one and two in joined-stream coordinates.</summary>
    /// <param name="chunkSize">The existing 4096-byte or 16384-byte physical chunk size.</param>
    /// <param name="memberSize">The bounded exact size of each member.</param>
    /// <returns>The complete independent source with its fixed two-entry table and exact member bodies.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The requested chunk size or member extent is unsupported.</exception>
    internal static byte[] Build(int chunkSize, int memberSize)
    {
        if (chunkSize is not (4096 or 16384))
        {
            throw new ArgumentOutOfRangeException(nameof(chunkSize));
        }
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(memberSize);
        var data = new byte[checked(HeaderLength + 2 * memberSize)];
        BinaryPrimitives.WriteInt32BigEndian(data, chunkSize);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), data.Length);
        data[8] = 4;
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(9), HeaderLength);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(13), HeaderLength + memberSize);
        data.AsSpan(HeaderLength, memberSize).Fill(1);
        data.AsSpan(HeaderLength + memberSize, memberSize).Fill(2);
        return data;
    }

    /// <summary>Writes only the numbered physical chunks of this fixed two-member fixture into its owned directory.</summary>
    /// <param name="directory">The existing isolated synthetic directory.</param>
    /// <param name="chunkSize">The chosen existing physical chunk size.</param>
    /// <param name="memberSize">The exact bounded size of both independent member bodies.</param>
    /// <param name="token">The test cancellation token for source publication.</param>
    /// <returns>The original game.0 naming path and complete independently authored bytes.</returns>
    internal static async Task<(string Path, byte[] Data)> WriteAsync(string directory, int chunkSize,
        int memberSize, CancellationToken token)
    {
        var data = Build(chunkSize, memberSize);
        for (var offset = 0; offset < data.Length; offset += chunkSize)
        {
            var chunk = data.AsMemory(offset, Math.Min(chunkSize, data.Length - offset));
            await File.WriteAllBytesAsync(Path.Combine(directory, $"game.{offset / chunkSize}"), chunk, token);
        }
        return (Path.Combine(directory, "game.0"), data);
    }
}
