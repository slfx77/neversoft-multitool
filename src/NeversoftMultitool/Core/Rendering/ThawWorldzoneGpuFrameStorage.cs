// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Rendering;

/// <summary>Reusable CPU storage for one in-flight or published WorldZone frame.</summary>
/// <remarks>The caller may reuse this storage only after its previous frame's upload has ended.</remarks>
internal sealed class ThawWorldzoneGpuFrameStorage
{
    private int[] _cursors = [];
    private uint[] _words = [];

    internal List<ThawWorldzoneGpuTriangle> Triangles { get; } = [];
    internal List<ThawWorldzoneGpuDraw> Draws { get; } = [];

    internal Span<int> ResetCursors(int length)
    {
        if (length > _cursors.Length)
        {
            _cursors = new int[length];
        }
        else
        {
            _cursors.AsSpan(0, length).Clear();
        }

        return _cursors.AsSpan(0, length);
    }

    internal Memory<uint> ReserveTileWords(int length, int maximum)
    {
        if (length > _words.Length)
        {
            var grown = Math.Min(maximum, _words.Length + (long)_words.Length / 2);
            _words = new uint[Math.Max(length, (int)grown)];
        }

        return _words.AsMemory(0, length);
    }
}
