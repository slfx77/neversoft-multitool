// SPDX-License-Identifier: 0BSD
using System.Runtime.InteropServices;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>Reads flags explicitly assigned by the original story-reset script.</summary>
internal static class QbStoryNodeFlags
{
    private static readonly uint Initializer = Key.HashLower("game_progress_set_initial_story_mode_nodeflags");
    private static readonly Word[] TableStart = [T.EndOfLine, "flags", T.Equals, T.StartArray, T.EndOfLine];
    private static readonly Word[] ApplyTable =
    [
        T.EndArray, T.EndOfLine,
        "GetArraySize", "flags", T.EndOfLine,
        "i", T.Equals, Word.Integer(0), T.EndOfLine,
        T.KeywordBegin, T.EndOfLine,
        "ChangeNodeFlag", T.OpenParenth, T.Arg, "flags", T.StartArray, T.Arg, "i", T.EndArray, T.CloseParenth, T.EndOfLine,
        "i", T.Equals, T.OpenParenth, T.Arg, "i", T.Add, Word.Integer(1), T.CloseParenth, T.EndOfLine,
        T.KeywordRepeat, T.Arg, "array_size", T.EndOfLine
    ];
    private static readonly Word[] Project8BarrierDebugTail =
    [
        T.KeywordIf, T.OpenParenth, "all_levels_unlocked", T.Equals, Word.Integer(1), T.CloseParenth, T.EndOfLine,
        "debug_remove_all_zone_barriers", T.EndOfLine, T.KeywordEndIf, T.EndOfLine, T.KeywordEndScript
    ];

    internal static Dictionary<uint, bool>? ReadInitializer(QbFile file, CancellationToken token,
        bool allowProject8BarrierDebugTail = false)
    {
        token.ThrowIfCancellationRequested();
        var matches = file.Items.Where(item => item.NameChecksum == Initializer).Take(2).ToArray();
        if (matches is not [{ Kind: QbItemKind.Script } script])
        {
            return null;
        }

        // QbFile indexes the synthetic section header and name before the original script bytecode.
        var body = CollectionsMarshal.AsSpan(file.Tokens)[(script.StartTokenIndex + 2)..script.EndTokenIndex];
        if (!MatchesAt(body, TableStart))
        {
            return null;
        }
        var assignment = body[TableStart.Length..];
        var flags = new Dictionary<uint, bool>();
        while (assignment is [{ Type: T.StartStruct }, { Type: T.Name } flag, { Type: T.Integer, IntValue: 0 or 1 } value,
            { Type: T.EndStruct }, { Type: T.EndOfLine or T.EndOfLineNumber }, ..])
        {
            token.ThrowIfCancellationRequested();
            // ChangeNodeFlag applies every row in order, including repeated keys.
            flags[flag.NameChecksum] = value.IntValue == 1;
            assignment = assignment[5..];
        }
        if (flags.Count == 0 || !MatchesAt(assignment, ApplyTable))
        {
            return null;
        }

        var ending = assignment[ApplyTable.Length..];
        var appliedBody = body[..(body.Length - ending.Length)];
        return IsContiguousBody(appliedBody, ending, token) &&
               (ending is [{ Type: T.KeywordEndScript }] ||
                allowProject8BarrierDebugTail && IsProject8Ending(ending))
            ? flags : null;
    }

    private static bool IsProject8Ending(ReadOnlySpan<QbToken> ending)
    {
        if (ending.Length != Project8BarrierDebugTail.Length || !MatchesAt(ending, Project8BarrierDebugTail))
        {
            return false;
        }
        // The sectioned Project 8 script carries branch operands in the token gaps at 1–2 and 4.
        ReadOnlySpan<int> offsets = [0, 3, 5, 10, 11, 16, 17, 18, 23, 24, 25, 26];
        for (var i = 0; i < offsets.Length; i++)
        {
            if (ending[i].Offset - ending[0].Offset != offsets[i])
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsContiguousBody(ReadOnlySpan<QbToken> body, ReadOnlySpan<QbToken> ending, CancellationToken token)
    {
        // The general QB reader can resynchronize after unknown bytes. Reject gaps in the assignment loop.
        long offset = 0;
        foreach (var word in body)
        {
            token.ThrowIfCancellationRequested();
            if (word.Offset != offset)
            {
                return false;
            }
            offset += word.Type is T.Name or T.Integer or T.EndOfLineNumber ? 5 : 1;
        }
        return ending.Length > 0 && ending[0].Offset == offset;
    }

    private static bool MatchesAt(ReadOnlySpan<QbToken> body, ReadOnlySpan<Word> expected)
    {
        if (body.Length < expected.Length)
        {
            return false;
        }
        for (var i = 0; i < expected.Length; i++)
        {
            if (!expected[i].Matches(body[i]))
            {
                return false;
            }
        }
        return true;
    }

    private readonly record struct Word(T Type, uint Value)
    {
        public static implicit operator Word(T type) => new(type, 0);
        public static implicit operator Word(string name) => new(T.Name, Key.HashLower(name));
        internal static Word Integer(uint value) => new(T.Integer, value);

        internal bool Matches(QbToken token) => Type switch
        {
            T.EndOfLine => token.Type is T.EndOfLine or T.EndOfLineNumber,
            T.Name => token.Type == T.Name && token.NameChecksum == Value,
            T.Integer => token.Type == T.Integer && token.IntValue == Value,
            _ => token.Type == Type
        };
    }
}
