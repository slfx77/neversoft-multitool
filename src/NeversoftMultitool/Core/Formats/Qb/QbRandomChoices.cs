// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Where the choices of a script's random operators begin and end.</summary>
/// <remarks>
///     The operator stores the distance to the first token of every choice. Each choice but the last ends with a jump to what
///     follows the operator.
/// </remarks>
internal sealed class QbRandomChoices
{
    private const int HeaderSize = 1 + sizeof(uint);
    private const int JumpSize = 1 + sizeof(int);

    private readonly IReadOnlyList<QbToken> _tokens;
    private readonly int _end;
    private readonly Dictionary<int, Mark> _marks = [];
    private readonly Dictionary<int, Operator> _operators = [];

    /// <summary>Finds the choices among the tokens of a script.</summary>
    /// <param name="tokens">The file's tokens.</param>
    /// <param name="start">The first token.</param>
    /// <param name="end">The token after the last one.</param>
    internal QbRandomChoices(IReadOnlyList<QbToken> tokens, int start, int end)
    {
        _tokens = tokens;
        _end = end;
        for (var i = start; i < end; i++)
        {
            if (tokens[i].RandomItems is { Length: > 0 } items && FindStarts(i, items) is { } starts &&
                FindEnd(starts) is { } found)
            {
                // The jump at the end of a choice does not belong to it.
                _operators.Add(i, new Operator([.. starts.Select((from, choice) => new Choice(
                    from, choice + 1 < starts.Length ? starts[choice + 1] - 1 : found, items[choice].Weight))], found));
                _marks[found] = Before(found) with { Ends = Before(found).Ends + 1 };
                for (var choice = 0; choice < starts.Length; choice++)
                {
                    _marks[starts[choice]] = Before(starts[choice]) with { Weight = items[choice].Weight };
                }
            }
        }
    }

    /// <summary>What happens before a token.</summary>
    /// <param name="Ends">How many operators end there.</param>
    /// <param name="Weight">How often the choice that begins there is taken, or zero when none begins.</param>
    internal readonly record struct Mark(int Ends, int Weight);

    /// <summary>One choice of an operator.</summary>
    /// <param name="Start">Its first token.</param>
    /// <param name="End">The token after its last one.</param>
    /// <param name="Weight">How often it is taken.</param>
    internal readonly record struct Choice(int Start, int End, int Weight);

    /// <summary>A random operator.</summary>
    /// <param name="Choices">What it chooses from.</param>
    /// <param name="End">The token after it.</param>
    internal sealed record Operator(IReadOnlyList<Choice> Choices, int End);

    /// <summary>Whether the choices of the operator at an index were found.</summary>
    internal bool Knows(int index) => _operators.ContainsKey(index);

    /// <summary>The operator at an index, or null when there is none whose choices were found.</summary>
    internal Operator? At(int index) => _operators.GetValueOrDefault(index);

    /// <summary>What happens before the token at an index.</summary>
    internal Mark Before(int index) => _marks.GetValueOrDefault(index);

    private int[]? FindStarts(int random, (ushort Weight, int JumpOffset)[] items)
    {
        if (random + 1 >= _tokens.Count)
        {
            return null;
        }

        var slots = _tokens[random + 1].Offset - sizeof(int) * items.Length;
        var weights = slots - _tokens[random].Offset - HeaderSize;
        if (weights != 0 && weights != sizeof(ushort) * items.Length)
        {
            return null;
        }

        var starts = new int[items.Length];
        var last = random;
        for (var i = 0; i < starts.Length; i++)
        {
            if (Find(last + 1, slots + sizeof(int) * (i + 1) + items[i].JumpOffset) is not { } start)
            {
                return null;
            }

            starts[i] = last = start;
        }

        // Only a line end can stand between the operator and its first choice.
        return Enumerable.Range(random + 1, starts[0] - random - 1).All(index => IsLineEnd(_tokens[index])) ? starts : null;
    }

    private int? FindEnd(int[] starts)
    {
        int? end = null;
        for (var i = 1; i < starts.Length; i++)
        {
            if (_tokens[starts[i] - 1] is not { Type: QbTokenType.Jump } jump ||
                Find(starts[^1], jump.Offset + JumpSize + jump.JumpOffset) is not { } target || target != (end ?? target))
            {
                return null;
            }

            end = target;
        }

        // A single choice has no jump. It ends with its line.
        return end ?? Enumerable.Range(starts[0], _end - starts[0]).Cast<int?>().FirstOrDefault(index => IsLineEnd(_tokens[index!.Value]));
    }

    // The distances count from the beginning of a script, and some files count every script from zero.
    private int? Find(int from, long offset)
    {
        for (var i = from; i <= _end && i < _tokens.Count && _tokens[i].Offset <= offset; i++)
        {
            if (_tokens[i].Offset == offset)
            {
                return i;
            }
        }

        return null;
    }

    private static bool IsLineEnd(QbToken token) => token.Type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber;
}
