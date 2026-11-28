using System.Numerics;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Bounded literal QB values shared by WorldZone object and node metadata readers.</summary>
internal static class Ps2WorldzoneQbValues
{
    private const int MaxValueDepth = 64;
    private const int MaxCollectionItems = 200_000;

    internal static bool TryParseGlobals(QbFile qb, out IReadOnlyDictionary<uint, IValue> globals)
    {
        var parsed = new Dictionary<uint, IValue>();
        var ambiguous = new HashSet<uint>();

        foreach (var item in qb.Items)
        {
            if (item.Kind != QbItemKind.Global ||
                item.StartTokenIndex < 0 ||
                item.EndTokenIndex <= item.StartTokenIndex ||
                item.EndTokenIndex > qb.Tokens.Count ||
                item.StartTokenIndex + 2 >= item.EndTokenIndex)
            {
                continue;
            }

            var start = item.StartTokenIndex;
            if (qb.Tokens[start].Type != QbTokenType.Name ||
                qb.Tokens[start + 1].Type != QbTokenType.Equals)
            {
                continue;
            }

            var index = start + 2;
            if (!TryReadValue(qb.Tokens, ref index, item.EndTokenIndex, 0, out var value))
            {
                continue;
            }

            while (index < item.EndTokenIndex && qb.Tokens[index].Type is
                       QbTokenType.EndOfLine or QbTokenType.EndOfLineNumber)
            {
                index++;
            }

            if (index != item.EndTokenIndex)
            {
                continue;
            }

            if (!parsed.TryAdd(item.NameChecksum, value))
            {
                ambiguous.Add(item.NameChecksum);
            }
        }

        foreach (var checksum in ambiguous)
        {
            parsed.Remove(checksum);
        }

        globals = parsed;
        return parsed.Count > 0;
    }

    private static bool TryReadValue(
        IReadOnlyList<QbToken> tokens,
        ref int index,
        int end,
        int depth,
        out IValue value)
    {
        value = null!;
        if (depth > MaxValueDepth || index < 0 || index >= end || index >= tokens.Count)
        {
            return false;
        }

        var token = tokens[index];
        switch (token.Type)
        {
            case QbTokenType.Name:
            case QbTokenType.Enum:
                value = new NameValue(token.NameChecksum);
                index++;
                return true;

            case QbTokenType.Vector:
                value = new VectorValue(new Vector3(token.FloatX, token.FloatY, token.FloatZ));
                index++;
                return true;

            case QbTokenType.Pair:
                value = new PairValue(new Vector2(token.FloatX, token.FloatY));
                index++;
                return true;

            case QbTokenType.Integer:
            case QbTokenType.EndOfLineNumber:
                value = new IntegerValue(token.IntValue);
                index++;
                return true;

            case QbTokenType.HexInteger:
                value = new IntegerValue(unchecked((int)token.HexValue));
                index++;
                return true;

            case QbTokenType.Float:
                value = new FloatValue(token.FloatValue);
                index++;
                return true;

            case QbTokenType.String:
            case QbTokenType.LocalString:
                value = new StringValue(token.StringValue ?? string.Empty);
                index++;
                return true;

            case QbTokenType.StartArray:
                {
                    index++;
                    var items = new List<IValue>();
                    while (index < end && tokens[index].Type != QbTokenType.EndArray)
                    {
                        if (items.Count >= MaxCollectionItems ||
                            !TryReadValue(tokens, ref index, end, depth + 1, out var child))
                        {
                            return false;
                        }

                        items.Add(child);
                    }

                    if (index >= end || tokens[index].Type != QbTokenType.EndArray)
                    {
                        return false;
                    }

                    index++;
                    value = new ArrayValue(items);
                    return true;
                }

            case QbTokenType.StartStruct:
                {
                    index++;
                    var members = new List<StructMember>();
                    while (index < end && tokens[index].Type != QbTokenType.EndStruct)
                    {
                        if (members.Count >= MaxCollectionItems)
                        {
                            return false;
                        }

                        if (tokens[index].Type == QbTokenType.Name)
                        {
                            var key = tokens[index].NameChecksum;
                            if (index + 1 < end && tokens[index + 1].Type == QbTokenType.Equals)
                            {
                                index += 2;
                                if (!TryReadValue(tokens, ref index, end, depth + 1, out var fieldValue))
                                {
                                    return false;
                                }

                                members.Add(new StructMember(key, fieldValue, null));
                            }
                            else
                            {
                                members.Add(new StructMember(null, null, key));
                                index++;
                            }

                            continue;
                        }

                        // Unkeyed values occur in some structs but have no bearing on
                        // NodeArray inheritance. Parse them to preserve synchronization.
                        if (!TryReadValue(tokens, ref index, end, depth + 1, out _))
                        {
                            return false;
                        }
                    }

                    if (index >= end || tokens[index].Type != QbTokenType.EndStruct)
                    {
                        return false;
                    }

                    index++;
                    value = new StructValue(members);
                    return true;
                }

            default:
                return false;
        }
    }

    internal static bool TryGetNumber(ResolvedStruct value, uint key, out float number)
    {
        number = 0f;
        if (!value.Fields.TryGetValue(key, out var field))
        {
            return false;
        }

        switch (field)
        {
            case FloatValue floatValue when float.IsFinite(floatValue.Float):
                number = floatValue.Float;
                return true;
            case IntegerValue integerValue:
                number = integerValue.Integer;
                return true;
            default:
                return false;
        }
    }

    internal static bool TryGetIntTriple(ResolvedStruct value, uint key, out (int R, int G, int B) triple)
    {
        triple = default;
        if (!value.Fields.TryGetValue(key, out var field) ||
            field is not ArrayValue { Items.Count: 3 } array ||
            array.Items[0] is not IntegerValue r ||
            array.Items[1] is not IntegerValue g ||
            array.Items[2] is not IntegerValue b)
        {
            return false;
        }

        triple = (r.Integer, g.Integer, b.Integer);
        return true;
    }

    internal static bool TryGetName(ResolvedStruct value, uint key, out uint checksum)
    {
        checksum = 0;
        if (!value.Fields.TryGetValue(key, out var field) || field is not NameValue name)
        {
            return false;
        }

        checksum = name.Checksum;
        return true;
    }

    internal static bool TryGetVector(ResolvedStruct value, uint key, out Vector3 vector)
    {
        vector = default;
        if (!value.Fields.TryGetValue(key, out var field) || field is not VectorValue item)
        {
            return false;
        }

        vector = item.Vector;
        return true;
    }

    internal static bool IsFinite(Vector3 value)
    {
        return float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    }

    internal interface IValue;

    internal sealed record NameValue(uint Checksum) : IValue;

    internal sealed record VectorValue(Vector3 Vector) : IValue;

    internal sealed record PairValue(Vector2 Pair) : IValue;

    internal sealed record IntegerValue(int Integer) : IValue;

    internal sealed record FloatValue(float Float) : IValue;

    internal sealed record StringValue(string String) : IValue;

    internal sealed record ArrayValue(IReadOnlyList<IValue> Items) : IValue;

    internal sealed record StructValue(IReadOnlyList<StructMember> Members) : IValue;

    internal readonly record struct StructMember(uint? Key, IValue? Value, uint? BareName);

    internal sealed record ResolvedStruct(
        IReadOnlyDictionary<uint, IValue> Fields,
        IReadOnlySet<uint> Flags);
}
