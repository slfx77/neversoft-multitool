// SPDX-License-Identifier: 0BSD

using System.Text;
using NeversoftMultitool.Core.Formats.Archives;
using CompressedFixture = NeversoftMultitool.Tests.Core.Formats.Archives.CompressedPreRetainedFixture;

namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Builds small independent plain PRE layouts and reuses the existing literal-only compressed PRE fixtures.</summary>
internal static class NestedPreCapturedInputFixture
{
    /// <summary>Creates an original parent occurrence with the requested already supported PRE-family extension.</summary>
    /// <param name="size">The complete nested archive extent.</param>
    /// <param name="extension">The exact PRE-family extension to exercise.</param>
    /// <returns>A directory-qualified original occurrence, never looked up by its repeated name.</returns>
    internal static ArchiveEntry Entry(long size, string extension = ".pre")
        => new() { Name = "child" + extension, Directory = "packages", Size = size };

    /// <summary>Builds the plain grammar independently or delegates compressed fixture construction without a production writer.</summary>
    /// <param name="revision">One selects plain PRE; two through four select existing compressed layouts.</param>
    /// <param name="files">Original names, decoded expectations and compressed flags; plain PRE stores every payload raw.</param>
    /// <returns>The complete independent archive bytes.</returns>
    internal static byte[] Package(int revision, params (string Name, byte[] Payload, bool Compressed)[] files)
    {
        if (revision != 1)
        {
            return CompressedFixture.Simple(revision, files);
        }
        using var output = new MemoryStream();
        using var writer = new BinaryWriter(output, Encoding.ASCII, leaveOpen: true);
        writer.Write((uint)files.Length);
        foreach (var file in files)
        {
            Align(writer);
            writer.Write(Encoding.ASCII.GetBytes(file.Name + "\0"));
            Align(writer);
            writer.Write((uint)file.Payload.Length);
            writer.Write(file.Payload);
        }
        return output.ToArray();
    }

    /// <summary>Appends only the zero padding required by the independent plain PRE field grammar.</summary>
    /// <param name="writer">The borrowed fixture writer and its current output position.</param>
    private static void Align(BinaryWriter writer)
    {
        while ((writer.BaseStream.Position & 3) != 0)
        {
            writer.Write((byte)0);
        }
    }
}
