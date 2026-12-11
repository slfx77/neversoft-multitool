// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>An authored numeric or vector dimension, without assuming its runtime units or purpose.</summary>
internal sealed record DhjWiiZoneDimension(float? Scalar, Vector3? Vector);

/// <summary>Detached literal node fields in original array order and original game coordinates.</summary>
/// <remarks>Null denotes absent, ambiguous or unsupported data. CreatedAtStart is not inferred from a class.
/// Template identifies the single local struct reference; it does not assert that unrelated runtime flags are understood.</remarks>
internal sealed record DhjWiiZoneNode(int Index, uint? Name, uint? Class, bool ClassInherited, uint? Template,
    Vector3? Pos, Vector3? Angles, bool? CreatedAtStart, DhjWiiZoneDimension? Size, DhjWiiZoneDimension? Scale)
{
    /// <summary>Original Model string-key identity in the owning Wii text dictionary, never a coerced integer.</summary>
    internal uint? ModelStringIndex { get; init; }
}

/// <summary>Reads the original node script owned by one standalone Downhill Jam Wii course scene.</summary>
internal static class DhjWiiZoneNodes
{
    private const long MaximumScriptBytes = 16 * 1024 * 1024;
    private static readonly uint NameKey = Key.HashLower("Name");
    private static readonly uint ClassKey = Key.HashLower("Class");
    private static readonly uint PosKey = Key.HashLower("Pos");
    private static readonly uint AnglesKey = Key.HashLower("Angles");
    private static readonly uint CreatedKey = Key.HashLower("CreatedAtStart");
    private static readonly uint SizeKey = Key.HashLower("Size");
    private static readonly uint ScaleKey = Key.HashLower("Scale");
    private static readonly uint ModelKey = Key.HashLower("Model");

    /// <summary>Reopens the exact physical owner and verifies the previously selected main scene occurrence.</summary>
    internal static IReadOnlyList<DhjWiiZoneNode> Read(DhjWiiZoneSection section,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(section);
        token.ThrowIfCancellationRequested();
        var name = Path.GetFileName(section.PackagePath);
        if (!name.EndsWith(".pak.ngc", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("Wii zone nodes require their original standalone zone package.");
        }
        var zone = name[..^8];
        using var input = File.OpenRead(section.PackagePath);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token);
        var main = Main(entries, zone, token);
        if (main.Offset != section.Scene.Offset || main.Size != section.Scene.Size ||
            main.PakAssetChecksum != section.Scene.PakAssetChecksum ||
            main.PakTypeHash != section.Scene.PakTypeHash ||
            main.PakParentChecksum != section.Scene.PakParentChecksum || section.Scene.InCompanion)
        {
            throw new InvalidDataException("The selected Wii main scene is not the original package occurrence.");
        }
        return Read(input, entries, zone, token);
    }

    /// <summary>Borrows an already opened primary cursor and its original header-relative entry list.</summary>
    /// <remarks>The cursor may advance but is never disposed. Returned records retain no script, stream or archive.</remarks>
    internal static IReadOnlyList<DhjWiiZoneNode> Read(Stream primary, IReadOnlyList<ArchiveEntry> entries,
        string zone, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(primary);
        ArgumentNullException.ThrowIfNull(entries);
        token.ThrowIfCancellationRequested();
        var main = Main(entries, zone, token);
        var path = $"worlds\\worldzones\\{zone}\\{zone}.qb";
        var nodeScript = RequireMember(entries, path, ".nqb", token);
        if (nodeScript.PakParentChecksum != main.PakAssetChecksum)
        {
            throw new InvalidDataException("The original Wii node script does not belong to the selected main scene.");
        }
        var script = DhjWiiGhostAppearance.ReadSectionedScript(primary, nodeScript, path,
            MaximumScriptBytes, token, literalGlobalsOnly: true);
        return Read(script, zone, token);
    }

    /// <summary>Projects literal metadata only; unknown classes and non-struct array items remain represented.</summary>
    internal static IReadOnlyList<DhjWiiZoneNode> Read(Thps3ProQb script, string zone,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(script);
        ValidateZone(zone);
        token.ThrowIfCancellationRequested();
        var result = new List<DhjWiiZoneNode>();
        foreach (var value in script.RequireGlobal(zone + "_NodeArray").Elements())
        {
            token.ThrowIfCancellationRequested();
            result.Add(ReadNode(script, value, result.Count, token));
        }
        return result.AsReadOnly();
    }

    private static ArchiveEntry Main(IReadOnlyList<ArchiveEntry> entries, string zone, CancellationToken token)
    {
        ValidateZone(zone);
        return RequireMember(entries, $"worlds\\worldzones\\{zone}\\{zone}.scn", ".geom", token);
    }

    private static void ValidateZone(string zone)
    {
        if (string.IsNullOrEmpty(zone) || !DhjWiiZoneSection.IsZone(zone))
        {
            throw new InvalidDataException("The original Wii zone name is invalid.");
        }
    }

    private static ArchiveEntry RequireMember(IReadOnlyList<ArchiveEntry> entries, string path, string type,
        CancellationToken token)
    {
        var key = Key.HashLower(path);
        ArchiveEntry? found = null;
        foreach (var entry in entries)
        {
            token.ThrowIfCancellationRequested();
            if (entry.PakAssetChecksum != key)
            {
                continue;
            }
            if (found is not null || entry.PakTypeHash != Key.HashLower(type) || entry.InCompanion ||
                entry.IsCompressed || entry.Size <= 0 || entry.Offset < 0)
            {
                throw new InvalidDataException($"The original Wii member '{path}' is ambiguous or invalid.");
            }
            found = entry;
        }
        return found ?? throw new InvalidDataException($"The original Wii member '{path}' is missing.");
    }

    private static DhjWiiZoneNode ReadNode(Thps3ProQb script, Thps3ProQb.Value value, int index,
        CancellationToken token)
    {
        var empty = new DhjWiiZoneNode(index, null, null, false, null, null, null, null, null, null);
        if (value.Kind != QbTokenType.StartStruct)
        {
            return empty;
        }
        LiteralFields local;
        try { local = Fields(value, token); }
        catch (InvalidDataException) { return empty; }
        var effective = Expand(script, local, [], out var template, token) ?? local;
        var classKey = Identifier(effective, ClassKey);
        return new(index, Identifier(local, NameKey), classKey,
            classKey.HasValue && !local.Values.ContainsKey(ClassKey), template,
            Vector(effective, PosKey), Vector(effective, AnglesKey), Flag(effective, CreatedKey),
            Dimension(effective, SizeKey), Dimension(effective, ScaleKey))
        {
            // The sectioned parser exposes native QbKeyString values as NAME tokens, as it does
            // for Wii appearance dictionaries. Integer and hex-pointer tokens remain inadmissible.
            ModelStringIndex = Identifier(effective, ModelKey)
        };
    }

    private static LiteralFields? Expand(Thps3ProQb script, LiteralFields local, HashSet<uint> visiting,
        out uint? template, CancellationToken token)
    {
        template = null;
        Thps3ProQb.Value? inherited = null;
        foreach (var name in local.Bare)
        {
            token.ThrowIfCancellationRequested();
            if (script.IsAmbiguousGlobal(name))
            {
                return null;
            }
            if (script.Global(name) is not { Kind: QbTokenType.StartStruct } candidate)
            {
                continue;
            }
            if (template.HasValue)
            {
                template = null;
                return null;
            }
            template = name;
            inherited = candidate;
        }
        if (template is not { } key || inherited is not { } source)
        {
            return local;
        }
        if (visiting.Count >= 32 || !visiting.Add(key))
        {
            return null;
        }
        LiteralFields? parent;
        try { parent = Expand(script, Fields(source, token), visiting, out _, token); }
        catch (InvalidDataException) { return null; }
        finally { visiting.Remove(key); }
        if (parent is null)
        {
            return null;
        }
        foreach (var (name, data) in local.Values)
        {
            parent.Values[name] = data;
        }
        return parent;
    }

    private static LiteralFields Fields(Thps3ProQb.Value value, CancellationToken token)
    {
        var result = new LiteralFields();
        foreach (var (name, data) in value.Fields())
        {
            token.ThrowIfCancellationRequested();
            var key = name.Key;
            if (key == NameKey || key == ClassKey || key == PosKey || key == AnglesKey ||
                key == CreatedKey || key == SizeKey || key == ScaleKey || key == ModelKey)
            {
                if (!result.Values.TryAdd(key, new(data)))
                {
                    result.Values[key] = null; // An ambiguous field cannot silently choose its first occurrence.
                }
            }
            else if (data is null)
            {
                result.Bare.Add(key);
            }
        }
        return result;
    }

    private static uint? Identifier(LiteralFields fields, uint key) =>
        fields.Values.GetValueOrDefault(key)?.Value is { Kind: QbTokenType.Name } value ? value.Key : null;

    private static Vector3? Vector(LiteralFields fields, uint key)
    {
        if (fields.Values.GetValueOrDefault(key)?.Value is not { Kind: QbTokenType.Vector } value)
        {
            return null;
        }
        var vector = value.Vector;
        return float.IsFinite(vector.X) && float.IsFinite(vector.Y) && float.IsFinite(vector.Z) ? vector : null;
    }

    private static bool? Flag(LiteralFields fields, uint key)
    {
        if (fields.Values.GetValueOrDefault(key) is not { } field)
        {
            return null;
        }
        return field.Value is null ? true : field.Value is { Kind: QbTokenType.Integer } value
            ? value.Integer switch { 0 => false, 1 => true, _ => (bool?)null } : null;
    }

    private static DhjWiiZoneDimension? Dimension(LiteralFields fields, uint key)
    {
        if (Vector(fields, key) is { } vector)
        {
            return new(null, vector);
        }
        if (fields.Values.GetValueOrDefault(key)?.Value is not { } value ||
            value.Kind is not (QbTokenType.Float or QbTokenType.Integer))
        {
            return null;
        }
        try { return new(value.Number, null); }
        catch (InvalidDataException) { return null; }
    }

    private sealed record LiteralField(Thps3ProQb.Value? Value);
    private sealed class LiteralFields
    {
        internal Dictionary<uint, LiteralField?> Values { get; } = [];
        internal List<uint> Bare { get; } = [];
    }
}
