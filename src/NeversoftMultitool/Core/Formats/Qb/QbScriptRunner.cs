// SPDX-License-Identifier: 0BSD

using System.Globalization;
using System.Text;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Runs the small scripts a game keeps beside its data, such as the rules that keep two pieces of clothing apart.</summary>
/// <param name="functions">Finds a script function by name.</param>
/// <param name="questions">The host's commands that a condition can ask.</param>
/// <param name="command">
///     Runs one of the game's own commands with its parameters and the caller's, and returns its answer, or null when it is not
///     one this host offers.
/// </param>
/// <remarks>
///     It knows conditions, choices, counted loops, assignments, calls and a few commands that only compute. Anything else stops
///     the run, so a script never has half its effect without notice.
/// </remarks>
internal sealed class QbScriptRunner(Func<uint, QbScriptBody?> functions, IReadOnlySet<uint> questions,
    Func<uint, QbScriptParameters, QbScriptParameters, bool?> command)
{
    private const int MaximumDepth = 32;
    private const int MaximumSteps = 100_000;

    private static readonly uint GotParam = QbChecksum.HashLower("GotParam");
    private static readonly uint ChecksumEquals = QbChecksum.HashLower("ChecksumEquals");
    private static readonly uint AppendSuffix = QbChecksum.HashLower("AppendSuffixToChecksum");
    private static readonly uint FormatText = QbChecksum.HashLower("FormatText");
    private static readonly uint Nothing = QbChecksum.HashLower("nullscript");
    // The retail games print a failed assertion's text at most, and go on.
    private static readonly uint Assertion = QbChecksum.HashLower("script_assert");

    private int _depth;
    private int _steps;

    private enum Flow
    {
        Next,
        Break,
        Return
    }

    /// <summary>Runs a script.</summary>
    /// <param name="script">The script.</param>
    /// <param name="arguments">The parameters it is called with, or null for none.</param>
    /// <exception cref="InvalidDataException">The script uses something this runner does not know.</exception>
    internal void Run(QbScriptBody script, QbScriptParameters? arguments = null)
    {
        if (++_depth > MaximumDepth)
        {
            throw script.Source.Bad("The scripts call each other without an end.");
        }

        var locals = new QbScriptParameters();
        if (!script.Defaults.IsEmpty)
        {
            locals.Append(Line(script, script.Defaults, locals).Arguments());
        }

        if (arguments is not null)
        {
            locals.Append(arguments);
        }

        Run(script, 0, script.Lines.Count, locals);
        _depth--;
    }

    /// <summary>Whether a name in a condition is a question to the game and not a value.</summary>
    internal bool Knows(uint name) => name == GotParam || name == ChecksumEquals || questions.Contains(name);

    /// <summary>Runs a command or a script function.</summary>
    /// <returns>Its answer. A script function and a command without an answer say yes.</returns>
    internal bool Call(uint name, QbScriptParameters arguments, QbScriptParameters locals, QbScriptBody caller)
    {
        if (name == GotParam)
        {
            return arguments.Flags.All(locals.Has);
        }

        if (name == ChecksumEquals)
        {
            return arguments.Value("a") is uint first && arguments.Value("b") is uint second && first == second;
        }

        if (name == AppendSuffix)
        {
            locals.Set("appended_id", Extend(arguments.Name("Base"), arguments.Value("SuffixString") as string ?? ""));
            return true;
        }

        if (name == FormatText)
        {
            locals.Set(arguments.Name("ChecksumName"), QbChecksum.HashLower(Format(arguments)));
            return true;
        }

        if (name == Nothing || name == Assertion)
        {
            return true;
        }

        if (command(name, arguments, locals) is { } answer)
        {
            return answer;
        }

        Run(functions(name) ?? throw caller.Source.Bad($"The script command '{caller.Source.ResolveName(name)}' is not known."), arguments);
        return true;
    }

    private Flow Run(QbScriptBody script, int from, int to, QbScriptParameters locals)
    {
        for (var i = from; i < to; i++)
        {
            if (++_steps > MaximumSteps)
            {
                throw script.Source.Bad("A script does not end.");
            }

            var line = Line(script, script.Lines[i], locals);
            switch (line.First)
            {
                case QbTokenType.KeywordIf:
                    {
                        var (otherwise, end) = Branches(script, i, to);
                        var (start, stop) = line.Condition() ? (i + 1, otherwise) : (Math.Min(otherwise + 1, end), end);
                        var flow = Run(script, start, stop, locals);
                        if (flow != Flow.Next)
                        {
                            return flow;
                        }

                        i = end;
                        break;
                    }
                case QbTokenType.KeywordSwitch:
                    {
                        var (start, stop, end) = Choice(script, i, to, line.Value(), locals);
                        var flow = Run(script, start, stop, locals);
                        if (flow != Flow.Next)
                        {
                            return flow;
                        }

                        i = end;
                        break;
                    }
                case QbTokenType.KeywordBegin:
                    {
                        var end = Closing(script, i, to, QbTokenType.KeywordBegin, QbTokenType.KeywordRepeat);
                        var times = Line(script, script.Lines[end], locals).Count();
                        for (var turn = 0; turn < times; turn++)
                        {
                            var flow = Run(script, i + 1, end, locals);
                            if (flow == Flow.Return)
                            {
                                return flow;
                            }

                            if (flow == Flow.Break)
                            {
                                break;
                            }
                        }

                        i = end;
                        break;
                    }
                case QbTokenType.KeywordBreak:
                    return Flow.Break;
                case QbTokenType.KeywordReturn:
                    return Flow.Return;
                default:
                    line.Perform();
                    break;
            }
        }

        return Flow.Next;
    }

    private QbScriptLine Line(QbScriptBody script, ReadOnlyMemory<QbToken> tokens, QbScriptParameters locals) =>
        new(this, script, tokens, locals);

    // The line of the else (or of the endif when there is none), and the line of the endif.
    private static (int Else, int End) Branches(QbScriptBody script, int at, int to)
    {
        var otherwise = -1;
        var depth = 0;
        for (var i = at + 1; i < to; i++)
        {
            switch (script.Lines[i].Span[0].Type)
            {
                case QbTokenType.KeywordIf:
                    depth++;
                    break;
                case QbTokenType.KeywordElse when depth == 0:
                    otherwise = i;
                    break;
                case QbTokenType.KeywordElseIf when depth == 0:
                    throw script.Source.Bad("A script uses elseif.");
                case QbTokenType.KeywordEndIf when depth-- == 0:
                    return (otherwise < 0 ? i : otherwise, i);
            }
        }

        throw script.Source.Bad("A script's condition has no end.");
    }

    private static int Closing(QbScriptBody script, int at, int to, QbTokenType open, QbTokenType close)
    {
        var depth = 0;
        for (var i = at + 1; i < to; i++)
        {
            var type = script.Lines[i].Span[0].Type;
            if (type == open)
            {
                depth++;
            }
            else if (type == close && depth-- == 0)
            {
                return i;
            }
        }

        throw script.Source.Bad("A block of a script has no end.");
    }

    // The lines of the case with the value, or of the default, and the line of the endswitch.
    private (int Start, int Stop, int End) Choice(QbScriptBody script, int at, int to, object? value, QbScriptParameters locals)
    {
        var end = Closing(script, at, to, QbTokenType.KeywordSwitch, QbTokenType.KeywordEndSwitch);
        var labels = new List<int>();
        var depth = 0;
        for (var i = at + 1; i < end; i++)
        {
            switch (script.Lines[i].Span[0].Type)
            {
                case QbTokenType.KeywordSwitch:
                    depth++;
                    break;
                case QbTokenType.KeywordEndSwitch:
                    depth--;
                    break;
                case QbTokenType.KeywordCase or QbTokenType.KeywordDefault when depth == 0:
                    labels.Add(i);
                    break;
            }
        }

        var chosen = labels.FindIndex(label => script.Lines[label].Span[0].Type == QbTokenType.KeywordCase
                                               && Equals(Line(script, script.Lines[label], locals).Value(), value));
        if (chosen < 0)
        {
            chosen = labels.FindIndex(label => script.Lines[label].Span[0].Type == QbTokenType.KeywordDefault);
        }

        return chosen < 0 ? (end, end, end) : (labels[chosen] + 1, chosen + 1 < labels.Count ? labels[chosen + 1] : end, end);
    }

    // A checksum carries on from where it stopped, so a suffix can be added to a name that is only known as a checksum.
    private static uint Extend(uint checksum, string suffix)
    {
        const uint polynomial = 0xEDB88320;
        foreach (var letter in suffix.ToLowerInvariant())
        {
            checksum ^= (byte)letter;
            for (var bit = 0; bit < 8; bit++)
            {
                checksum = (checksum & 1) != 0 ? (checksum >> 1) ^ polynomial : checksum >> 1;
            }
        }

        return checksum;
    }

    private static string Format(QbScriptParameters arguments)
    {
        var pattern = arguments.Text ?? throw new InvalidDataException("A script formats no text.");
        var text = new StringBuilder();
        for (var i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] != '%' || i + 1 == pattern.Length)
            {
                text.Append(pattern[i]);
                continue;
            }

            text.Append(Convert.ToString(arguments.Value(pattern[++i].ToString()), CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }
}
