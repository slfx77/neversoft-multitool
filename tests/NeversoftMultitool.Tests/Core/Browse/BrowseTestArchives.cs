// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Browse;

/// <summary>Tiny archives authored in memory for the Files tests: a WAD with its HED table, and a JAR.</summary>
internal static class BrowseTestArchives
{
    /// <summary>A WAD and its plaintext HED table, entries in the order given.</summary>
    /// <param name="files">Entry names, '/'-separated, and their bytes.</param>
    /// <returns>The WAD bytes and the HED bytes, to write side by side as NAME.WAD and NAME.HED.</returns>
    internal static (byte[] Wad, byte[] Hed) Wad(params (string Name, byte[] Data)[] files)
    {
        using var wad = new MemoryStream();
        using var hed = new MemoryStream();
        using (var writer = new BinaryWriter(hed, Encoding.ASCII, leaveOpen: true))
        {
            foreach (var (name, data) in files)
            {
                var offset = checked((uint)wad.Length);
                wad.Write(data);
                writer.Write(Encoding.ASCII.GetBytes(name + "\0"));
                writer.Write(new byte[(4 - hed.Length % 4) % 4]);
                writer.Write(offset);
                writer.Write(checked((uint)data.Length));
            }

            writer.Write((byte)0xFF);
        }

        return (wad.ToArray(), hed.ToArray());
    }

    /// <summary>A stored JAR: META-INF/MANIFEST.MF first, then the files given.</summary>
    /// <param name="files">Member paths, '/'-separated, and their bytes.</param>
    /// <returns>The JAR bytes.</returns>
    internal static byte[] Jar(params (string Path, byte[] Data)[] files)
    {
        using var data = new MemoryStream();
        using (var archive = new ZipArchive(data, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(archive, "META-INF/MANIFEST.MF", Encoding.ASCII.GetBytes("Manifest-Version: 1.0\r\n\r\n"));
            foreach (var (path, bytes) in files)
            {
                Add(archive, path, bytes);
            }
        }

        return data.ToArray();
    }

    /// <summary>Adds one stored member.</summary>
    /// <param name="archive">The JAR being written.</param>
    /// <param name="path">The member path.</param>
    /// <param name="bytes">The member bytes.</param>
    private static void Add(ZipArchive archive, string path, byte[] bytes)
    {
        using var stream = archive.CreateEntry(path, CompressionLevel.NoCompression).Open();
        stream.Write(bytes);
    }
}
