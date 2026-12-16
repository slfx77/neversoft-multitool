// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Townspeople;

/// <summary>Decides what the game leaves to chance. The same person always draws the same lots.</summary>
/// <param name="seed">The person.</param>
internal sealed class TownLots(uint seed)
{
    private uint _state = seed;

    /// <summary>The next lot, from zero up to one, by the generator of Numerical Recipes.</summary>
    internal float Draw()
    {
        _state = unchecked((_state * 1664525) + 1013904223);
        return (_state >> 8) / (float)(1 << 24);
    }
}
