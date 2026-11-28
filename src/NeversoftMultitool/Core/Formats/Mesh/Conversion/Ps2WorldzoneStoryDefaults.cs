// SPDX-License-Identifier: 0BSD
using System.Runtime.InteropServices;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;
using T = NeversoftMultitool.Core.Formats.Qb.QbTokenType;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads the node flags applied by the THAW PS2 offline career reset.</summary>
internal static class Ps2WorldzoneStoryDefaults
{
    private const string ChapterScript = "scripts/game/menu/chapter_info.qb.ps2";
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
        T.KeywordRepeat, T.Arg, "array_size", T.EndOfLine,
        T.KeywordEndScript
    ];

    internal static IReadOnlySet<uint>? TryRead(AssetSource worldzone, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(worldzone);
        token.ThrowIfCancellationRequested();
        if (worldzone.EntryName.EndsWith("_net.pak.ps2", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        var file = Ps2WorldzoneGameScripts.TryRead(worldzone, ChapterScript, token);
        return file is null ? null : ReadInitializer(file, token);
    }

    internal static HashSet<uint>? ReadInitializer(QbFile file, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var matches = file.Items.Where(item => item.NameChecksum == Initializer).Take(2).ToArray();
        if (matches is not [{ Kind: QbItemKind.Script } script])
        {
            return null;
        }
        // QbFile indexes the synthetic section header and name before the original script bytecode.
        var body = CollectionsMarshal.AsSpan(file.Tokens)[(script.StartTokenIndex + 2)..script.EndTokenIndex];
        if (!IsContiguousBody(body, token) || !StartsWith(body, TableStart))
        {
            return null;
        }
        body = body[TableStart.Length..];
        var enabled = new HashSet<uint>();
        var hasRows = false;
        while (body is [{ Type: T.StartStruct }, { Type: T.Name } flag, { Type: T.Integer, IntValue: 0 or 1 } value,
            { Type: T.EndStruct }, { Type: T.EndOfLine or T.EndOfLineNumber }, ..])
        {
            token.ThrowIfCancellationRequested();
            hasRows = true;
            // The script calls ChangeNodeFlag for each row in order, including repeated keys.
            if (value.IntValue == 1)
            {
                enabled.Add(flag.NameChecksum);
            }
            else
            {
                enabled.Remove(flag.NameChecksum);
            }
            body = body[5..];
        }
        return hasRows && body.Length == ApplyTable.Length && StartsWith(body, ApplyTable) ? enabled : null;
    }

    private static bool IsContiguousBody(ReadOnlySpan<QbToken> body, CancellationToken token)
    {
        // The general QB reader can resynchronize after unknown bytes. Every original opcode
        // in this initializer has a known width, including the statement separators.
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
        return true;
    }

    private static bool StartsWith(ReadOnlySpan<QbToken> body, ReadOnlySpan<Word> expected)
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
