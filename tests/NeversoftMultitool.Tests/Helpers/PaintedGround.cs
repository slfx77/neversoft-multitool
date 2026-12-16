// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Tests.Helpers;

/// <summary>Counts the pictures that this program paints itself, for ground that a PS2 level draws through a stored mask.</summary>
internal static class PaintedGround
{
    private const ulong ThroughMask = 0x54;

    /// <summary>Counts the painted pictures. Every other material must show the picture that its own register names.</summary>
    /// <param name="document">A PS2 level.</param>
    /// <returns>How many pictures are painted.</returns>
    internal static int Count(ModelDocument document)
    {
        var painted = new HashSet<int>();
        foreach (var material in document.Materials)
        {
            if (material.TextureIndex is not { } index)
            {
                continue;
            }

            var state = Assert.Single(material.NativeMetadata.OfType<Ps2GsRenderMetadata>());
            if (state.TextureChecksum == document.Textures[index].NativeChecksum)
            {
                continue;
            }

            Assert.Equal(ThroughMask, state.Alpha & 0xFF);
            painted.Add(index);
        }

        return painted.Count;
    }
}
