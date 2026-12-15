// SPDX-License-Identifier: 0BSD

using Slfx77.Multitool.Core.Assets;
using QbHash = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>One menu definition and the branches of its original builder script.</summary>
internal sealed record Thug2MenuLayout(AssetReference Source, string Script, long Offset,
    IReadOnlyList<Thug2MenuCall> Headers, IReadOnlyList<Thug2MenuCall> Items)
{
    internal string DisplayName => Headers.FirstOrDefault(static header => header.Caption is not null)?.Caption ?? Script;
}

/// <summary>A source-backed call which adds a menu or a menu item.</summary>
internal sealed record Thug2MenuCall(string Command, long Offset, string? Caption, string? Id,
    string? ChooseScript, string? BackScript, string? Callback, string? Position, string? Size,
    IReadOnlyList<string> Conditions);

/// <summary>Reads authored declarations from the identified classic THUG2 QB menu builders.</summary>
/// <remarks>Reads static call sites and retains the authored expressions and alternate branches.</remarks>
internal static class Thug2MenuLayoutReader
{
    private static readonly Dictionary<uint, string> MenuBuilders = Keys(
        "create_pause_menu", "create_mp_pause_menu", "create_options_menu", "create_real_cheats_menu",
        "create_controller_config_menu", "create_gamma_menu", "create_split_menu", "create_screen_menu",
        "create_display_menu");
    private static readonly Dictionary<uint, string> HeaderBuilders = Keys(
        "make_new_roundbar_menu", "make_new_themed_scrolling_menu", "make_new_themed_sub_menu");
    private static readonly Dictionary<uint, string> ItemBuilders = Keys(
        "add_roundbar_menu_item", "make_cheats_menu_item", "theme_menu_add_item");
    private static readonly uint Title = QbHash.HashLower("title");
    private static readonly uint Text = QbHash.HashLower("text");
    private static readonly uint Id = QbHash.HashLower("id");
    private static readonly uint Position = QbHash.HashLower("pos");
    private static readonly uint Size = QbHash.HashLower("dims");
    private static readonly uint Choose = QbHash.HashLower("pad_choose_script");
    private static readonly uint Back = QbHash.HashLower("pad_back_script");
    private static readonly uint ChooseParams = QbHash.HashLower("pad_choose_params");
    private static readonly uint BackParams = QbHash.HashLower("pad_back_params");
    private static readonly uint Callback = QbHash.HashLower("callback");

    internal static IReadOnlyList<Thug2MenuLayout> Read(QbFile file, AssetReference source, CancellationToken token)
    {
        // THUG ships scripts under the same names. Only THUG2's carry fast branches.
        if (!file.Tokens.Any(static entry => entry.IsFastBranch))
        {
            return [];
        }

        var layouts = new List<Thug2MenuLayout>();
        foreach (var item in file.Items)
        {
            token.ThrowIfCancellationRequested();
            if (item.Kind != QbItemKind.Script || !MenuBuilders.TryGetValue(item.NameChecksum, out var name) ||
                file.Tokens[item.EndTokenIndex - 1].Type != QbTokenType.KeywordEndScript)
            {
                continue;
            }

            var headers = new List<Thug2MenuCall>();
            var calls = new List<Thug2MenuCall>();
            var branches = new List<Branch>();
            foreach (var (start, end) in Statements(file.Tokens, item))
            {
                token.ThrowIfCancellationRequested();
                var command = file.Tokens[start];
                if (command.Type == QbTokenType.Name && HeaderBuilders.TryGetValue(command.NameChecksum, out var header))
                {
                    headers.Add(ReadCall(file, start, end, header, Title, BackParams, branches));
                }
                else if (command.Type == QbTokenType.Name && ItemBuilders.TryGetValue(command.NameChecksum, out var add))
                {
                    calls.Add(ReadCall(file, start, end, add, Text, ChooseParams, branches));
                }
                else
                {
                    UpdateBranches(file, start, end, branches);
                }
            }

            layouts.Add(new Thug2MenuLayout(source, name, file.Tokens[item.StartTokenIndex].Offset, headers, calls));
        }

        return layouts;
    }

    private static Dictionary<uint, string> Keys(params string[] names) =>
        names.ToDictionary(QbHash.HashLower, static name => name);

    private static IEnumerable<(int Start, int End)> Statements(List<QbToken> tokens, QbItem item)
    {
        var start = item.StartTokenIndex;
        var depth = 0;
        for (var index = start; index < item.EndTokenIndex; index++)
        {
            var type = tokens[index].Type;
            depth += type switch
            {
                QbTokenType.StartStruct or QbTokenType.StartArray or QbTokenType.OpenParenth => 1,
                QbTokenType.EndStruct or QbTokenType.EndArray or QbTokenType.CloseParenth => -1,
                _ => 0
            };
            if (depth <= 0 && type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber or QbTokenType.KeywordEndScript)
            {
                if (start < index)
                {
                    yield return (start, index);
                }

                start = index + 1;
                depth = 0;
            }
        }
    }

    private static Thug2MenuCall ReadCall(QbFile file, int start, int end, string command, uint captionField,
        uint paramsField, List<Branch> branches)
    {
        var arguments = Arguments(file.Tokens, start + 1, end);
        var callback = arguments.TryGetValue(paramsField, out var args)
            ? Scalar(file, Arguments(file.Tokens, args.Start, args.End), Callback)
            : null;
        return new Thug2MenuCall(command, file.Tokens[start].Offset, Scalar(file, arguments, captionField),
            Scalar(file, arguments, Id), Scalar(file, arguments, Choose), Scalar(file, arguments, Back), callback,
            Scalar(file, arguments, Position), Scalar(file, arguments, Size),
            branches.Select(static branch => branch.Description).ToArray());
    }

    private static Dictionary<uint, (int Start, int End)> Arguments(List<QbToken> tokens, int start, int end)
    {
        if (start < end && tokens[start].Type == QbTokenType.StartStruct)
        {
            start++;
        }

        var arguments = new Dictionary<uint, (int Start, int End)>();
        for (var i = start; i + 2 < end; i++)
        {
            if (tokens[i].Type != QbTokenType.Name || tokens[i + 1].Type != QbTokenType.Equals)
            {
                continue;
            }

            var value = i + 2;
            var valueEnd = ValueEnd(tokens, value, end);
            arguments.TryAdd(tokens[i].NameChecksum, (value, valueEnd));
            i = valueEnd - 1;
        }

        return arguments;
    }

    private static int ValueEnd(List<QbToken> tokens, int start, int end)
    {
        var open = tokens[start].Type;
        var close = open switch
        {
            QbTokenType.StartStruct => QbTokenType.EndStruct,
            QbTokenType.StartArray => QbTokenType.EndArray,
            QbTokenType.OpenParenth => QbTokenType.CloseParenth,
            _ => QbTokenType.Undefined
        };
        if (close == QbTokenType.Undefined)
        {
            return Math.Min(end, start + (open == QbTokenType.Arg ? 2 : 1));
        }

        var depth = 1;
        for (var index = start + 1; index < end; index++)
        {
            if (tokens[index].Type == open)
            {
                depth++;
            }
            else if (tokens[index].Type == close && --depth == 0)
            {
                return index + 1;
            }
        }

        return end;
    }

    private static string? Scalar(QbFile file, Dictionary<uint, (int Start, int End)> arguments, uint field)
    {
        if (!arguments.TryGetValue(field, out var range))
        {
            return null;
        }

        var token = file.Tokens[range.Start];
        return token.Type switch
        {
            QbTokenType.String or QbTokenType.LocalString => token.StringValue,
            QbTokenType.Name => file.ResolveName(token.NameChecksum),
            QbTokenType.Arg or QbTokenType.Pair => QbDecompiler.DecompileRange(file, range.Start, range.End).Trim(),
            _ => null
        };
    }

    private sealed record Branch(QbTokenType Begin, string Opening, string Description);

    private static void UpdateBranches(QbFile file, int start, int end, List<Branch> branches)
    {
        var type = file.Tokens[start].Type;
        if (type is QbTokenType.KeywordIf or QbTokenType.KeywordSwitch)
        {
            var opening = QbDecompiler.DecompileRange(file, start, end).Trim();
            branches.Add(new Branch(type, opening, opening));
        }
        else if (branches.LastOrDefault() is { } active)
        {
            var index = branches.Count - 1;
            if ((type == QbTokenType.KeywordEndIf && active.Begin == QbTokenType.KeywordIf) ||
                (type == QbTokenType.KeywordEndSwitch && active.Begin == QbTokenType.KeywordSwitch))
            {
                branches.RemoveAt(index);
            }
            else if ((type is QbTokenType.KeywordElse or QbTokenType.KeywordElseIf && active.Begin == QbTokenType.KeywordIf) ||
                     (type is QbTokenType.KeywordCase or QbTokenType.KeywordDefault && active.Begin == QbTokenType.KeywordSwitch))
            {
                var alternative = QbDecompiler.DecompileRange(file, start, end).Trim();
                branches[index] = active with { Description = active.Opening + " / " + alternative };
            }
        }
    }
}
