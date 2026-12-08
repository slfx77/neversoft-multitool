// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>One colour pulse of an animated PS1 packet scene: its key bytes and intervals and its serialized state.</summary>
/// <param name="Keys">The keys as the file stores them: red, green and blue bytes and an interval in Xblanks.</param>
/// <param name="KeyIndex">The serialized list position.</param>
/// <param name="Accumulator">The serialized time in the current key.</param>
internal sealed record PsxPacketSurfaceChannel(IReadOnlyList<PsxColourPulseKey> Keys, byte KeyIndex, byte Accumulator)
{
    /// <summary>The colour-table bytes the pulse holds after its pulse time.</summary>
    /// <param name="pulseTime">The total of the render setups' <c>dt</c> since the serialized state.</param>
    /// <returns>Red, green and blue as the engine writes them.</returns>
    internal (byte R, byte G, byte B) Evaluate(long pulseTime) =>
        PsxPacketPulseClock.Evaluate(Keys, KeyIndex, Accumulator, pulseTime);

    /// <summary>Whether the engine can walk this pulse: some key lasts, and the list position names a key.</summary>
    /// <returns>Whether it can.</returns>
    internal bool IsWalkable() =>
        Keys.Count is >= 1 and <= PsxPacketSurfaceEffects.MaximumKeys && KeyIndex < Keys.Count &&
        Keys.Any(static key => key.Interval != 0);

    /// <summary>Checks every channel of a table read back from a scene.</summary>
    /// <param name="channels">The channels.</param>
    /// <returns>The same channels.</returns>
    /// <exception cref="InvalidDataException">A channel cannot be walked.</exception>
    internal static IReadOnlyList<PsxPacketSurfaceChannel> Validate(IReadOnlyList<PsxPacketSurfaceChannel> channels)
    {
        if (channels.Any(static channel => !channel.IsWalkable()))
        {
            throw new InvalidDataException("A PS1 surface-effect channel has no lasting key or names no key.");
        }

        return channels;
    }
}
