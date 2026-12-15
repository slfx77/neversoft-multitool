// SPDX-License-Identifier: 0BSD

using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>The parameters of a running script or a call: named values, flags, and unnamed texts.</summary>
/// <remarks>
///     A value is an <see cref="int" />, a <see cref="float" />, a <see cref="string" />, a <see cref="uint" /> for a name, or
///     anything else a struct in a script can hold, which a script can only pass on.
/// </remarks>
internal sealed class QbScriptParameters
{
    private readonly Dictionary<uint, object> _values = [];
    private readonly HashSet<uint> _flags = [];

    /// <summary>The first text without a name, or null.</summary>
    internal string? Text { get; private set; }

    /// <summary>The names that stand without a value.</summary>
    internal IReadOnlySet<uint> Flags => _flags;

    internal void Set(uint name, object value) => _values[name] = value;

    internal void Set(string name, object value) => Set(QbChecksum.HashLower(name), value);

    internal void Flag(uint name) => _flags.Add(name);

    internal void AddText(string text) => Text ??= text;

    /// <summary>Whether a value or a flag has the name.</summary>
    internal bool Has(uint name) => _values.ContainsKey(name) || _flags.Contains(name);

    internal object? Value(uint name) => _values.GetValueOrDefault(name);

    internal object? Value(string name) => Value(QbChecksum.HashLower(name));

    /// <summary>The name a parameter holds.</summary>
    /// <exception cref="InvalidDataException">The call has no such parameter.</exception>
    internal uint Name(string name) => Value(name) as uint? ?? throw new InvalidDataException($"A script call has no name in '{name}'.");

    /// <summary>Adds everything another set holds, replacing values that share a name.</summary>
    internal void Append(QbScriptParameters other)
    {
        foreach (var (name, value) in other._values)
        {
            _values[name] = value;
        }

        _flags.UnionWith(other._flags);
        Text ??= other.Text;
    }

    /// <summary>Adds the fields and flags of a struct.</summary>
    internal void Append(IEnumerable<QbStructBuffer.Component> fields)
    {
        foreach (var field in fields)
        {
            if (field.NameChecksum == 0)
            {
                if (field.Value is uint flag)
                {
                    _flags.Add(flag);
                }
            }
            else if (field.Value is { } value)
            {
                _values[field.NameChecksum] = value;
            }
        }
    }
}
