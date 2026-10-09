using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Authors small DDX tables and exact original payload ranges without production writers.</summary>
internal static class DdxRetainedFixture
{
    /// <summary>Writes source-order entries with independent fixed-width names, relative offsets and ignored header words.</summary>
    /// <param name="entries">Names and exact payloads; duplicate names and zero-size payloads remain separate table slots.</param>
    /// <returns>The complete DDX bytes, with nonzero reserved and deliberately advisory file-size values.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An ASCII name exceeds its fixed 256-byte field.</exception>
    internal static byte[] Build(params (string Name, byte[] Payload)[] entries)
    {
        const int dataStartHeader = 16;
        const int entrySize = 264;
        var dataStart = checked(dataStartHeader + entrySize * entries.Length);
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write(0xC0FFEE42u);
        writer.Write(uint.MaxValue);
        writer.Write(checked((uint)dataStart));
        writer.Write(checked((uint)entries.Length));
        var relative = 0u;
        foreach (var entry in entries)
        {
            var name = Encoding.ASCII.GetBytes(entry.Name);
            if (name.Length > 256)
            {
                throw new ArgumentOutOfRangeException(nameof(entries));
            }
            writer.Write(relative);
            writer.Write(checked((uint)entry.Payload.Length));
            writer.Write(name);
            writer.Write(new byte[256 - name.Length]);
            relative = checked(relative + (uint)entry.Payload.Length);
        }
        foreach (var entry in entries)
        {
            writer.Write(entry.Payload);
        }
        writer.Flush();
        return output.ToArray();
    }
}
