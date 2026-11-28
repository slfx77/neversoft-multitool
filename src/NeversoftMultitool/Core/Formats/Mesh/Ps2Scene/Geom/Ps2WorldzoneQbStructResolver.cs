using QbKeyHash = NeversoftMultitool.Core.QbKey.QbKey;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbValues;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Resolves node-local fields over bounded, unambiguous QB structure inheritance.</summary>
internal sealed class Ps2WorldzoneQbStructResolver(IReadOnlyDictionary<uint, IValue> globals)
{
    private const int MaxInheritanceDepth = 64;
    private static readonly uint NameKey = QbKeyHash.HashLower("name");

    private readonly Dictionary<uint, ResolvedStruct?> _cache = new();

    internal bool TryResolveGlobal(uint checksum, out ResolvedStruct resolved)
    {
        return TryResolveGlobal(checksum, [], out resolved);
    }

    public bool TryResolveInline(StructValue value, out ResolvedStruct resolved)
    {
        return TryResolve(value, [], out resolved);
    }

    // Even an invalid declaration can name a sector claimed by a second row.
    // Suppress that association without disturbing independent activation gates.
    internal void RejectNodeNames(StructValue node, Ps2WorldzoneNodeLightGroups groups)
    {
        var pending = new Stack<StructValue>();
        var seen = new HashSet<uint>();
        pending.Push(node);
        while (pending.TryPop(out var current))
        {
            foreach (var member in current.Members)
            {
                if (member.Key == NameKey && member.Value is NameValue name)
                {
                    groups.Add(name.Checksum, null);
                }
                else if (member.BareName is { } key && seen.Add(key) &&
                         globals.TryGetValue(key, out var value) && value is StructValue template)
                {
                    pending.Push(template);
                }
            }
        }
    }

    private bool TryResolveGlobal(
        uint checksum,
        HashSet<uint> stack,
        out ResolvedStruct resolved)
    {
        resolved = null!;
        if (_cache.TryGetValue(checksum, out var cached))
        {
            if (cached == null)
            {
                return false;
            }

            resolved = cached;
            return true;
        }

        if (stack.Count >= MaxInheritanceDepth ||
            !stack.Add(checksum) ||
            !globals.TryGetValue(checksum, out var value) ||
            value is not StructValue structure ||
            !TryResolve(structure, stack, out resolved))
        {
            _cache[checksum] = null;
            return false;
        }

        stack.Remove(checksum);
        _cache[checksum] = resolved;
        return true;
    }

    private bool TryResolve(
        StructValue value,
        HashSet<uint> stack,
        out ResolvedStruct resolved)
    {
        var fields = new Dictionary<uint, IValue>();
        var flags = new HashSet<uint>();

        // Template references are independent of member order. Merge every
        // inherited struct first, rejecting conflicting bases, so explicit
        // node-local fields always win even when they precede the template in
        // the token stream.
        var localFields = new Dictionary<uint, IValue>();
        foreach (var member in value.Members)
        {
            if (member.BareName is not { } bareName ||
                !globals.TryGetValue(bareName, out var inheritedValue) ||
                inheritedValue is not StructValue)
            {
                continue;
            }

            if (!TryResolveGlobal(bareName, stack, out var inherited))
            {
                resolved = null!;
                return false;
            }

            foreach (var (inheritedKey, inheritedField) in inherited.Fields)
            {
                if (fields.TryGetValue(inheritedKey, out var existing) &&
                    existing != inheritedField)
                {
                    resolved = null!;
                    return false;
                }

                fields[inheritedKey] = inheritedField;
            }

            flags.UnionWith(inherited.Flags);
        }

        foreach (var member in value.Members)
        {
            if (member.BareName is { } bareName &&
                (!globals.TryGetValue(bareName, out var inheritedValue) ||
                 inheritedValue is not StructValue))
            {
                flags.Add(bareName);
                continue;
            }

            if (member.Key is not { } key || member.Value == null)
            {
                continue;
            }

            if (localFields.TryGetValue(key, out var existing) && existing != member.Value)
            {
                resolved = null!;
                return false;
            }

            localFields[key] = member.Value;
        }

        foreach (var (key, localValue) in localFields)
        {
            fields[key] = localValue;
        }

        resolved = new ResolvedStruct(fields, flags);
        return true;
    }
}
