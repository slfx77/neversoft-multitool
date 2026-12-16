using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.RenderWare;

/// <summary>Reads literal global values in the THPS3 appearance scripts without executing their functions.</summary>
internal sealed class Thps3ProQb
{
    private readonly QbFile _file;
    private readonly QbToken[] _tokens;
    private readonly int[] _ends;
    private readonly Dictionary<uint, int> _globals = [];
    private readonly Dictionary<uint, int> _functions = [];
    private readonly HashSet<QbToken> _lineStarts = [];
    private readonly int[] _stored;

    internal Thps3ProQb(QbFile file, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(file);
        _file = file;
        var kept = new List<QbToken>(file.Tokens.Count);
        var stored = new List<int>(file.Tokens.Count);
        var startsLine = false;
        for (var i = 0; i < file.Tokens.Count; i++)
        {
            var t = file.Tokens[i];
            if (IsLineEnd(t))
            {
                startsLine = true;
            }
            else if (HasMeaning(t))
            {
                kept.Add(t);
                stored.Add(i);
                if (startsLine)
                {
                    _lineStarts.Add(t);
                    startsLine = false;
                }
            }
        }

        _tokens = [.. kept];
        _stored = [.. stored];
        _ends = new int[_tokens.Length];
        var opens = new Stack<int>();
        var script = -1;
        for (var i = 0; i < _tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var kind = _tokens[i].Type;
            if (kind == QbTokenType.KeywordScript)
            {
                if (script >= 0) throw Bad("A script is nested inside another script.");
                script = i;
                // A script inside a literal is a value of it. The name behind the keyword can be its first command.
                if (opens.Count == 0 && i + 1 < _tokens.Length && _tokens[i + 1].Type == QbTokenType.Name)
                    Index(_functions, _tokens[i + 1].NameChecksum, i);
            }
            if (script >= 0)
            {
                if (kind == QbTokenType.KeywordEndScript)
                {
                    _ends[script] = i;
                    script = -1;
                }
                continue;
            }
            if (opens.Count == 0 && kind == QbTokenType.Name && i + 2 < _tokens.Length &&
                _tokens[i + 1].Type == QbTokenType.Equals)
            {
                Index(_globals, _tokens[i].NameChecksum, i + 2);
            }
            if (kind is QbTokenType.StartArray or QbTokenType.StartStruct)
            {
                opens.Push(i);
            }
            else if (kind is QbTokenType.EndArray or QbTokenType.EndStruct)
            {
                if (!opens.TryPop(out var start) || (_tokens[start].Type == QbTokenType.StartArray) !=
                    (kind == QbTokenType.EndArray)) throw Bad("A literal has mismatched brackets.");
                _ends[start] = i;
            }
        }
        if (script >= 0 || opens.Count != 0) throw Bad("A script or literal is incomplete.");
    }

    private static void Index(Dictionary<uint, int> locations, uint key, int index)
    {
        if (!locations.TryAdd(key, index)) locations[key] = -1;
    }

    /// <summary>The functions the file defines once.</summary>
    internal IEnumerable<uint> FunctionNames => _functions.Where(static entry => entry.Value >= 0).Select(static entry => entry.Key);

    /// <summary>The values the file defines once.</summary>
    internal IEnumerable<uint> GlobalNames => _globals.Where(static entry => entry.Value >= 0).Select(static entry => entry.Key);

    internal bool IsAmbiguousGlobal(uint key) => _globals.TryGetValue(key, out var index) && index < 0;

    internal Value? Global(uint key)
    {
        if (!_globals.TryGetValue(key, out var i)) return null;
        return i < 0 ? throw Bad($"Ambiguous global '{_file.ResolveName(key)}'.") : new Value(this, i);
    }

    internal Value RequireGlobal(string name) => Global(QbChecksum.HashLower(name)) ??
        throw Bad($"Missing global '{name}'.");

    internal InvalidDataException Bad(string detail) => new($"{_file.FileName}: {detail}");
    internal string FileName => _file.FileName;
    internal string ResolveName(uint key) => _file.ResolveName(key);

    internal static bool Named(QbToken token, string name) => token.Type == QbTokenType.Name &&
        token.NameChecksum == QbChecksum.HashLower(name);

    internal static bool Assigns(ReadOnlySpan<QbToken> tokens, int start, string field, QbTokenType kind) =>
        Named(tokens[start], field) && tokens[start + 1].Type == QbTokenType.Equals && tokens[start + 2].Type == kind;

    /// <summary>Returns a defined function's literal body, excluding its name and endscript tokens.</summary>
    internal ReadOnlyMemory<QbToken>? Function(uint key)
    {
        if (Extent(key) is not var (start, end))
        {
            // Not in one expression with the line below: there, null would turn into an empty body.
            return null;
        }

        return _tokens.AsMemory(start, end - start);
    }

    /// <summary>Splits a function's body into its lines for one run, with one choice in the place of every random operator.</summary>
    /// <param name="key">The function's name.</param>
    /// <param name="choose">Chooses by the weights.</param>
    /// <returns>The lines, or null when the file does not define the function.</returns>
    internal QbScriptBody? Lines(uint key, Func<IReadOnlyList<QbRandomChoices.Choice>, int> choose)
    {
        if (Extent(key) is not var (start, end))
        {
            return null;
        }

        var choices = new QbRandomChoices(_file.Tokens, _stored[start - 1], _stored[end]);
        var tokens = new List<QbToken>();
        var starts = new HashSet<int>();
        var startsLine = false;
        Take(_stored[start - 1] + 1, _stored[end]);
        return Lines(tokens.ToArray(), starts.Contains);

        void Take(int from, int to)
        {
            for (var i = from; i < to; i++)
            {
                var token = _file.Tokens[i];
                if (IsLineEnd(token))
                {
                    startsLine = true;
                }
                else if (choices.At(i) is { } random)
                {
                    var choice = random.Choices[choose(random.Choices)];
                    Take(choice.Start, choice.End);
                    i = random.End - 1;
                }
                else if (HasMeaning(token))
                {
                    if (startsLine)
                    {
                        starts.Add(tokens.Count);
                        startsLine = false;
                    }

                    tokens.Add(token);
                }
            }
        }
    }

    /// <summary>Splits a function's or an inline script's body into its lines, without running it.</summary>
    internal QbScriptBody Lines(ReadOnlyMemory<QbToken> body) => Lines(body, i => _lineStarts.Contains(body.Span[i]));

    private static bool IsLineEnd(QbToken token) => token.Type is QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber;

    private static bool HasMeaning(QbToken token) =>
        token.Type is not (QbTokenType.ChecksumName or QbTokenType.Comma or QbTokenType.DebugInfo);

    // Where a function's body begins and ends, without its name and the endscript.
    private (int Start, int End)? Extent(uint key)
    {
        if (!_functions.TryGetValue(key, out var start)) return null;
        if (start < 0) throw Bad($"Ambiguous function '{_file.ResolveName(key)}'.");
        start += 2;
        return (start, Array.FindIndex(_tokens, start, token => token.Type == QbTokenType.KeywordEndScript));
    }

    private QbScriptBody Lines(ReadOnlyMemory<QbToken> body, Func<int, bool> startsLine)
    {
        // A break inside brackets continues the line, as the game's own parser reads it.
        var starts = new List<int>();
        var depth = 0;
        for (var i = 0; i < body.Length; i++)
        {
            var token = body.Span[i];
            if (depth == 0 && startsLine(i))
            {
                starts.Add(i);
            }

            depth += token.Type switch
            {
                QbTokenType.StartStruct or QbTokenType.StartArray or QbTokenType.OpenParenth => 1,
                QbTokenType.EndStruct or QbTokenType.EndArray or QbTokenType.CloseParenth => -1,
                _ => 0
            };
        }

        var defaults = body[..(starts.Count == 0 ? body.Length : starts[0])];
        return new QbScriptBody(this, defaults,
            [.. starts.Select((start, i) => body[start..(i + 1 < starts.Count ? starts[i + 1] : body.Length)])]);
    }

    /// <summary>Recognizes a callback consisting solely of ReplaceSkinTexture with one literal input and a texture argument.</summary>
    internal Thps3ProTextureSwap? ReadReplacement(string target, string texture)
    {
        if (!_functions.TryGetValue(QbChecksum.HashLower(target), out var i) || i < 0 || i + 15 >= _tokens.Length)
            return null;
        if (!NameAt(i + 2, "ReplaceSkinTexture") || _tokens[i + 3].Type != QbTokenType.StartStruct ||
            !AssignmentAt(i + 4, "replace", QbTokenType.String) || !AssignmentAt(i + 7, "with", QbTokenType.Arg) ||
            !NameAt(i + 10, "texture") || !AssignmentAt(i + 11, "image_dir", QbTokenType.String) ||
            _tokens[i + 14].Type != QbTokenType.EndStruct || _tokens[i + 15].Type != QbTokenType.KeywordEndScript)
            return null;
        return new Thps3ProTextureSwap(new Value(this, i + 13).Text, new Value(this, i + 6).Text, texture);
    }

    private bool NameAt(int i, string name) =>
        _tokens[i].Type == QbTokenType.Name && _tokens[i].NameChecksum == QbChecksum.HashLower(name);

    private bool AssignmentAt(int i, string field, QbTokenType valueType) =>
        NameAt(i, field) && _tokens[i + 1].Type == QbTokenType.Equals && _tokens[i + 2].Type == valueType;

    /// <summary>One borrowed value with its complete nested extent. Sibling iteration skips each child's contents.</summary>
    internal readonly record struct Value(Thps3ProQb Source, int Index)
    {
        private QbToken Token => Source._tokens[Index];
        internal QbTokenType Kind => Token.Type;
        internal uint Key => Kind == QbTokenType.Name ? Token.NameChecksum :
            throw Source.Bad("Expected an identifier.");
        internal string Name => Source._file.ResolveName(Key);
        internal string Text => Kind is (QbTokenType.String or QbTokenType.LocalString) && Token.StringValue is { } text
            ? text : throw Source.Bad("Expected a string.");
        internal int Integer => Kind == QbTokenType.Integer ? Token.IntValue : throw Source.Bad("Expected an integer.");
        internal float Number => Kind == QbTokenType.Float && float.IsFinite(Token.FloatValue)
            ? Token.FloatValue : Integer;
        internal Vector3 Vector => Kind == QbTokenType.Vector
            ? new Vector3(Token.FloatX, Token.FloatY, Token.FloatZ) : throw Source.Bad("Expected a vector.");
        internal Vector2 Pair => Kind == QbTokenType.Pair
            ? new Vector2(Token.FloatX, Token.FloatY) : throw Source.Bad("Expected a pair.");
        internal bool Boolean => Integer switch { 0 => false, 1 => true, _ => throw Source.Bad("Expected zero or one.") };
        private int Next => Kind is QbTokenType.StartArray or QbTokenType.StartStruct or QbTokenType.KeywordScript
            ? Source._ends[Index] + 1 : Index + 1;

        // An option can own a named inline script. Its command arguments are not fields of the enclosing option.
        // From American Wasteland on the script is the value of a field, and the field's name is its name.
        internal IEnumerable<(uint Name, ReadOnlyMemory<QbToken> Commands)> InlineScripts()
        {
            foreach (var (key, data) in Fields())
            {
                if (data is { Kind: QbTokenType.KeywordScript } script)
                    yield return (key.Key, Source._tokens.AsMemory(script.Index + 1, Source._ends[script.Index] - script.Index - 1));
            }
            for (var i = Index + 1; i < Source._ends[Index];)
            {
                var child = new Value(Source, i);
                if (child.Kind == QbTokenType.Equals)
                {
                    i = new Value(Source, i + 1).Next;
                    continue;
                }
                if (child.Kind == QbTokenType.KeywordScript)
                {
                    if (i + 1 >= Source._ends[i] || Source._tokens[i + 1].Type != QbTokenType.Name)
                        throw Source.Bad("Expected a named inline script.");
                    yield return (Source._tokens[i + 1].NameChecksum, Source._tokens.AsMemory(i + 2, Source._ends[i] - i - 2));
                }
                i = child.Next;
            }
        }

        internal IEnumerable<Value> Elements()
        {
            if (Kind != QbTokenType.StartArray) throw Source.Bad("Expected a list.");
            for (var i = Index + 1; i < Source._ends[Index];)
            {
                var value = new Value(Source, i);
                yield return value;
                i = value.Next;
            }
        }

        /// <summary>The values in a structure that have no name and are not names themselves, such as a list on its own.</summary>
        internal IEnumerable<Value> Unnamed()
        {
            if (Kind != QbTokenType.StartStruct) throw Source.Bad("Expected a structure.");
            var end = Source._ends[Index];
            for (var i = Index + 1; i < end;)
            {
                var value = new Value(Source, i);
                i = value.Next;
                if (value.Kind != QbTokenType.Name)
                {
                    yield return value;
                }
                else if (i < end && Source._tokens[i].Type == QbTokenType.Equals)
                {
                    i = new Value(Source, i + 1).Next;
                }
            }
        }

        internal IEnumerable<(Value Key, Value? Data)> Fields()
        {
            if (Kind != QbTokenType.StartStruct) throw Source.Bad("Expected a structure.");
            var end = Source._ends[Index];
            for (var i = Index + 1; i < end;)
            {
                var key = new Value(Source, i);
                i = key.Next;
                if (key.Kind != QbTokenType.Name) continue;
                if (i == end || Source._tokens[i].Type != QbTokenType.Equals)
                {
                    yield return (key, null);
                    continue;
                }
                if (++i >= end) throw Source.Bad($"Missing value for '{key.Name}'.");
                var data = new Value(Source, i);
                yield return (key, data);
                i = data.Next;
            }
        }

        internal Value? Field(string name)
        {
            var key = QbChecksum.HashLower(name);
            Value? value = null;
            foreach (var field in Fields())
            {
                if (field.Key.Key != key) continue;
                if (value.HasValue || !field.Data.HasValue) throw Source.Bad($"Invalid value for '{name}'.");
                value = field.Data;
            }
            return value;
        }

        internal Value Require(string name) => Field(name) ?? throw Source.Bad($"Missing field '{name}'.");

        internal bool Flag(string name)
        {
            var key = QbChecksum.HashLower(name);
            foreach (var field in Fields())
                if (field.Key.Key == key) return field.Data?.Boolean ?? true;
            return false;
        }
    }
}
