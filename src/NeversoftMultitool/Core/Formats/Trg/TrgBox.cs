using System.Diagnostics.CodeAnalysis;

namespace NeversoftMultitool.Core.Formats.Trg;

/// <summary>
///     One box of a TRG box loop, as KillEverythingInBox (0x85) and the
///     SetVisibilityInBox family (0x8D, 0xC0, 0xD1) store it: min x, y, z then
///     max x, y, z, in the whole units the file holds. The engines shift each
///     bound left by 12 into a 20.12 CVector, as they do for node positions
///     (<see cref="TrgPosition" /> raw coordinates).
/// </summary>
/// <remarks>
///     In <see cref="TrgCommand.Args" /> a box is six consecutive
///     <see cref="double" /> values on the same scale as
///     <see cref="TrgPosition.X" /> (the stored integer divided by 4096).
/// </remarks>
public readonly record struct TrgBox(int MinX, int MinY, int MinZ, int MaxX, int MaxY, int MaxZ)
{
    /// <summary>The number of <see cref="TrgCommand.Args" /> entries one box occupies.</summary>
    internal const int ArgumentCount = 6;

    private const double ArgumentScale = 4096.0;

    /// <summary>The opcode of KillEverythingInBox.</summary>
    internal const int KillEverythingInBoxOpcode = 0x85;

    /// <summary>
    ///     Reads the boxes of a KillEverythingInBox (0x85) command. Returns false
    ///     for any other command or for arguments that are not whole boxes.
    /// </summary>
    public static bool TryReadKillEverythingInBox(
        TrgCommand command,
        [NotNullWhen(true)] out IReadOnlyList<TrgBox>? boxes)
    {
        ArgumentNullException.ThrowIfNull(command);
        boxes = null;
        if (command.Opcode != KillEverythingInBoxOpcode)
        {
            return false;
        }

        if (command.Args is null)
        {
            boxes = Array.Empty<TrgBox>();
            return true;
        }

        return TryReadRun(command.Args, 0, out boxes);
    }

    /// <summary>The <see cref="TrgCommand.Args" /> value stored for one bound.</summary>
    internal static double ToArgument(int bound)
    {
        return bound / ArgumentScale;
    }

    /// <summary>
    ///     Reads the boxes stored from <paramref name="start" /> to the end of
    ///     <paramref name="args" />; false unless every remaining entry belongs to
    ///     a whole box.
    /// </summary>
    internal static bool TryReadRun(
        IReadOnlyList<object> args,
        int start,
        [NotNullWhen(true)] out IReadOnlyList<TrgBox>? boxes)
    {
        boxes = null;
        var remaining = args.Count - start;
        if (remaining < 0 || remaining % ArgumentCount != 0)
        {
            return false;
        }

        var bounds = new int[remaining];
        for (var i = 0; i < remaining; i++)
        {
            if (args[start + i] is not double value)
            {
                return false;
            }

            var bound = Math.Round(value * ArgumentScale);
            if (double.IsNaN(bound) || bound < int.MinValue || bound > int.MaxValue)
            {
                return false;
            }

            bounds[i] = (int)bound;
        }

        var result = new TrgBox[remaining / ArgumentCount];
        for (var i = 0; i < result.Length; i++)
        {
            var b = i * ArgumentCount;
            result[i] = new TrgBox(bounds[b], bounds[b + 1], bounds[b + 2], bounds[b + 3], bounds[b + 4], bounds[b + 5]);
        }

        boxes = result;
        return true;
    }
}
