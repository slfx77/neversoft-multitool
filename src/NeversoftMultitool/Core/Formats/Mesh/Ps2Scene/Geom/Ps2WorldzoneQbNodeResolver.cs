using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using QbKeyHash = NeversoftMultitool.Core.QbKey.QbKey;
using StructResolver = NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbStructResolver;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbValues;
using static NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom.Ps2WorldzoneQbObjectResolver;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

/// <summary>Projects authored activation, lightgroup and local-light metadata from owned WorldZone node QBs.</summary>
internal static class Ps2WorldzoneQbNodeResolver
{
    private static readonly uint ClassKey = QbKeyHash.HashLower("Class");
    private static readonly uint NameKey = QbKeyHash.HashLower("name");
    private static readonly uint PositionKey = QbKeyHash.HashLower("pos");
    private static readonly uint LevelGeometryValue = QbKeyHash.HashLower("levelgeometry");
    private static readonly uint LevelObjectValue = QbKeyHash.HashLower("levelobject");
    private static readonly uint LightGroupKey = QbKeyHash.HashLower("lightgroup");
    // Retail sector construction (SLUS_212.95, 0x15B9BC–0x15BB50) initializes this group before reading node overrides.
    private static readonly uint OutdoorGroup = QbKeyHash.HashLower("outdoor");
    private static readonly uint CreatedAtStartFlag = QbKeyHash.HashLower("CreatedAtStart");
    private static readonly uint AbsentInNetGamesFlag = QbKeyHash.HashLower("AbsentInNetGames");
    // How the name of a zone's script file ends.
    private const string ZoneScripts = "_scripts";
    private static readonly uint OccluderFlag = QbKeyHash.HashLower("occluder");
    private static readonly uint CreatedFromVariableKey = QbKeyHash.HashLower("createdfromvariable");
    private static readonly uint CreatedFromTodKey = QbKeyHash.HashLower("createdfromtod");
    private static readonly uint LevelLightValue = QbKeyHash.HashLower("levellight");
    private static readonly uint BrightnessKey = QbKeyHash.HashLower("brightness");
    private static readonly uint InnerRadiusKey = QbKeyHash.HashLower("innerradius");
    private static readonly uint OuterRadiusKey = QbKeyHash.HashLower("outerradius");
    private static readonly uint ColorKey = QbKeyHash.HashLower("color");
    private static readonly uint ExcludeLevelFlag = QbKeyHash.HashLower("excludelevel");
    private static readonly uint ExcludeSkaterFlag = QbKeyHash.HashLower("excludeskater");

    /// <summary>
    ///     Maps every LevelGeometry node's name checksum to its authored
    ///     activation gates, across all node-array QBs in the pak. Nodes whose
    ///     duplicate declarations disagree are dropped (ambiguous evidence);
    ///     identical re-declarations collapse. Level-MDL leaves join this map
    ///     through the name of the OBJECT node that owns them in the original sector tree.
    /// </summary>
    internal static IReadOnlyDictionary<uint, Ps2WorldzoneNodeGates> ResolveLevelGeometryGates(
        byte[] pakBytes,
        IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> typedEntries, CancellationToken token = default)
        => ReadLevelGeometryGates(pakBytes, typedEntries, null, token);

    internal static IReadOnlyDictionary<uint, Ps2WorldzoneNodeGates> ResolveLevelGeometryGates(
        byte[] pakBytes, IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> typedEntries,
        out IReadOnlyDictionary<uint, uint> lightGroups, CancellationToken token = default)
    {
        var associations = new Ps2WorldzoneNodeLightGroups();
        var gates = ReadLevelGeometryGates(pakBytes, typedEntries, associations, token);
        lightGroups = associations.Groups;
        return gates;
    }

    private static IReadOnlyDictionary<uint, Ps2WorldzoneNodeGates> ReadLevelGeometryGates(
        byte[] pakBytes, IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> typedEntries,
        Ps2WorldzoneNodeLightGroups? associations, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(pakBytes);
        ArgumentNullException.ThrowIfNull(typedEntries);
        token.ThrowIfCancellationRequested();

        var gates = new Dictionary<uint, Ps2WorldzoneNodeGates>();
        var ambiguous = new HashSet<uint>();
        foreach (var (typeHash, entry) in typedEntries)
        {
            token.ThrowIfCancellationRequested();
            if (typeHash != NodeQbTypeHash || !IsInPackage(pakBytes, entry))
            {
                continue;
            }

            QbFile qb;
            try
            {
                using var stream = new MemoryStream(pakBytes, (int)entry.Offset, (int)entry.Size, writable: false);
                qb = QbFile.Parse(stream, entry.FullName, token);
            }
            catch (Exception exception) when (exception is InvalidDataException || IsOptionalQbParseFailure(exception))
            {
                continue;
            }

            if (!TryParseGlobals(qb, out var globals))
            {
                continue;
            }

            var resolver = new StructResolver(globals);
            var ownerArray = TryGetOwnerName(entry.Name, out var owner) ? QbKeyHash.HashLower(owner + "_NodeArray") : (uint?)null;
            var unresolvedGlobals = associations == null ? null : qb.Items
                .Where(item => item.Kind == QbItemKind.Global && !globals.ContainsKey(item.NameChecksum))
                .Select(static item => item.NameChecksum).ToHashSet();
            foreach (var (name, value) in globals)
            {
                if (value is not ArrayValue array)
                {
                    continue;
                }

                CollectLevelGeometryGates(array, resolver, gates, ambiguous, name == ownerArray ? associations : null,
                    unresolvedGlobals, token);
            }
        }

        foreach (var checksum in ambiguous)
        {
            gates.Remove(checksum);
        }

        ApplyStartScripts(pakBytes, typedEntries, gates, token);
        return gates;
    }

    // A zone's scripts are a file of another type than its nodes.
    private static void ApplyStartScripts(byte[] package, IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> entries,
        Dictionary<uint, Ps2WorldzoneNodeGates> gates, CancellationToken token)
    {
        foreach (var (_, entry) in entries)
        {
            if (!TryGetOwnerName(entry.Name, out var file) || !file.EndsWith(ZoneScripts, StringComparison.OrdinalIgnoreCase) ||
                !TryReadEntry(package, entry, out var data))
            {
                continue;
            }

            QbFile scripts;
            try
            {
                scripts = QbFile.Parse(data, entry.FullName);
            }
            catch (Exception exception) when (IsOptionalQbParseFailure(exception))
            {
                continue;
            }

            foreach (var (node, state) in ZoneStartScript.Read(scripts, file[..^ZoneScripts.Length], token))
            {
                if (gates.TryGetValue(node, out var gate) && gate.IsScripted)
                {
                    gates[node] = state == 0 ? gate with { CreatedAtStart = true } : gate with { CreatedFromVariable = state };
                }
            }
        }
    }

    private static void CollectLevelGeometryGates(
        ArrayValue array,
        StructResolver resolver,
        Dictionary<uint, Ps2WorldzoneNodeGates> gates,
        HashSet<uint> ambiguous, Ps2WorldzoneNodeLightGroups? associations, HashSet<uint>? unresolvedGlobals,
        CancellationToken token)
    {
        foreach (var item in array.Items)
        {
            token.ThrowIfCancellationRequested();
            // LevelGeometry sectors AND levelobject movables (wrecking balls,
            // laptops — their meshes/shadows are level-MDL leaves too) carry
            // the same activation gates.
            if (item is not StructValue node)
            {
                continue;
            }
            if (!resolver.TryResolveInline(node, out var resolved))
            {
                if (associations is not null)
                {
                    resolver.RejectNodeNames(node, associations);
                }
                continue;
            }
            if (!TryGetName(resolved, ClassKey, out var classValue) ||
                (classValue != LevelGeometryValue && classValue != LevelObjectValue) ||
                !TryGetName(resolved, NameKey, out var nodeName))
            {
                continue;
            }

            TryGetName(resolved, CreatedFromVariableKey, out var variable);
            TryGetName(resolved, CreatedFromTodKey, out var tod);
            var gate = new Ps2WorldzoneNodeGates(
                resolved.Flags.Contains(CreatedAtStartFlag),
                variable,
                tod,
                resolved.Flags.Contains(AbsentInNetGamesFlag),
                resolved.Flags.Contains(OccluderFlag));
            if (!gates.TryAdd(nodeName, gate) && gates[nodeName] != gate)
            {
                ambiguous.Add(nodeName);
            }
            if (associations is not null)
            {
                uint? group = resolved.Fields.TryGetValue(LightGroupKey, out var field)
                    ? (field as NameValue)?.Checksum : OutdoorGroup;
                if (resolved.Flags.Contains(LightGroupKey) || unresolvedGlobals is { Count: > 0 } && resolved.Flags.Overlaps(unresolvedGlobals))
                {
                    group = null;
                }
                associations.Add(nodeName, group);
            }
        }
    }

    /// <summary>
    ///     Collects every authored <c>Class = levellight</c> node across the
    ///     pak's node-array QBs. Field defaults follow the engine's parse
    ///     (THUG cfuncs.cpp:6417-6494: Brightness 100, radii 300, colour
    ///     white); duplicate declarations keep first-wins order.
    /// </summary>
    internal static IReadOnlyList<Ps2WorldzoneLevelLight> ResolveLevelLights(
        byte[] pakBytes,
        IReadOnlyList<(uint TypeHash, ArchiveEntry Entry)> typedEntries)
    {
        ArgumentNullException.ThrowIfNull(pakBytes);
        ArgumentNullException.ThrowIfNull(typedEntries);

        var lights = new List<Ps2WorldzoneLevelLight>();
        var seen = new HashSet<uint>();
        foreach (var (typeHash, entry) in typedEntries)
        {
            if (typeHash != NodeQbTypeHash || !TryReadEntry(pakBytes, entry, out var qbBytes))
            {
                continue;
            }

            QbFile qb;
            try
            {
                qb = QbFile.Parse(qbBytes, entry.FullName);
            }
            catch (Exception exception) when (IsOptionalQbParseFailure(exception))
            {
                continue;
            }

            if (!TryParseGlobals(qb, out var globals))
            {
                continue;
            }

            var resolver = new StructResolver(globals);
            foreach (var (_, value) in globals)
            {
                if (value is not ArrayValue array)
                {
                    continue;
                }

                CollectLevelLights(array, resolver, lights, seen);
            }
        }

        return lights;
    }

    private static void CollectLevelLights(
        ArrayValue array,
        StructResolver resolver,
        List<Ps2WorldzoneLevelLight> lights,
        HashSet<uint> seen)
    {
        foreach (var item in array.Items)
        {
            if (item is not StructValue node ||
                !resolver.TryResolveInline(node, out var resolved) ||
                !TryGetName(resolved, ClassKey, out var classValue) ||
                classValue != LevelLightValue ||
                !TryGetName(resolved, NameKey, out var nodeName) ||
                !TryGetVector(resolved, PositionKey, out var position) ||
                !IsFinite(position) ||
                !seen.Add(nodeName))
            {
                continue;
            }

            TryGetName(resolved, CreatedFromTodKey, out var tod);
            TryGetName(resolved, CreatedFromVariableKey, out var variable);
            var (r, g, b) = TryGetIntTriple(resolved, ColorKey, out var color)
                ? color
                : (255, 255, 255);
            lights.Add(new Ps2WorldzoneLevelLight(
                nodeName,
                position,
                r, g, b,
                TryGetNumber(resolved, BrightnessKey, out var brightness) ? brightness : 100f,
                TryGetNumber(resolved, InnerRadiusKey, out var inner) ? inner : 300f,
                TryGetNumber(resolved, OuterRadiusKey, out var outer) ? outer : 300f,
                resolved.Flags.Contains(ExcludeLevelFlag),
                resolved.Flags.Contains(ExcludeSkaterFlag),
                tod,
                variable));
        }
    }

}
