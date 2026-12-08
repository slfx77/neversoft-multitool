// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

internal sealed record DhjWiiZoneLink(uint NodeChecksum, string Zone, IReadOnlyList<uint> Links);

/// <summary>Original Wii scene and texture entries in one physical zone package. Positions remain in game space.</summary>
internal sealed record DhjWiiZoneSection(string PackagePath, ArchiveEntry Scene, ArchiveEntry Texture)
{
    internal static bool IsZone(string name) => name.StartsWith("Z_", StringComparison.OrdinalIgnoreCase)
        && name.Length > 2 && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    internal static string ResolvePackage(string install, string zone, CancellationToken token)
    {
        if (!IsZone(zone))
        {
            throw new InvalidDataException("The original Wii zone name is invalid.");
        }
        return DhjWiiGhostAssets.ResolvePath(install, $"worlds/worldZones/{zone}/{zone}.pak.ngc", token);
    }

    internal static DhjWiiZoneSection Open(string install, string zone, CancellationToken token)
    {
        var path = ResolvePackage(install, zone, token);
        return ReadPackage(path, $"worlds\\worldzones\\{zone}\\{zone}", token);
    }

    internal static DhjWiiZoneSection OpenSky(string install, string sky, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(sky) || !sky.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_'))
        {
            throw new InvalidDataException("The original Wii sky name is invalid.");
        }
        var path = DhjWiiGhostAssets.ResolvePath(install, $"skies/{sky}/{sky}.pak.ngc", token);
        return ReadPackage(path, $"skies\\{sky}\\{sky}", token);
    }

    private static DhjWiiZoneSection ReadPackage(string path, string prefix, CancellationToken token)
    {
        using var input = File.OpenRead(path);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token);
        var scene = RequireMember(entries, ".geom", prefix + ".scn");
        var texture = RequireMember(entries, ".tex", prefix + ".tex");
        if (scene.PakParentChecksum != texture.PakAssetChecksum)
        {
            throw new InvalidDataException("The original zone scene does not reference its texture bank.");
        }
        return new(path, scene, texture);
    }

    private static ArchiveEntry RequireMember(List<ArchiveEntry> entries, string type, string name)
    {
        var key = Key.HashLower(name);
        var matches = entries.Where(entry => entry.PakAssetChecksum == key).Take(2).ToArray();
        if (matches is [var match] && match.PakTypeHash == Key.HashLower(type) && !match.InCompanion)
        {
            return match;
        }
        throw new InvalidDataException($"Missing or ambiguous Wii course member '{name}'.");
    }
}

/// <summary>Authored zone adjacency from the Wii SkateZones table. Variants may reuse a physical scene.</summary>
internal sealed class DhjWiiZoneLinks
{
    private readonly string _install;
    private readonly Dictionary<uint, DhjWiiZoneLink> _nodes = [];

    private DhjWiiZoneLinks(string install) => _install = install;

    internal IReadOnlyList<DhjWiiZoneLink> HeadZones { get; private set; } = [];

    internal static DhjWiiZoneLinks Read(string qbPackage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var package = Path.GetFullPath(qbPackage);
        if (!Path.GetFileName(package).Equals("qb.pak.ngc", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException("The original Wii zone graph requires pak/qb.pak.ngc.");
        }
        var install = DhjWiiGhostAppearance.RequireInstallRoot(package);
        var text = DhjWiiGhostAssets.ReadDictionary(Path.Combine(install, "pak", "languages", "textdict.pak.ngc"), token);
        using var input = File.OpenRead(package);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token);
        return Read(install, text, input, entries, token);
    }

    internal static DhjWiiZoneLinks Read(string install, string[] text, Stream input,
        IReadOnlyList<ArchiveEntry> entries, CancellationToken token)
    {
        var script = DhjWiiGhostAppearance.ReadNamedScript(input, entries, "scripts/game/zone_links.qb.ngc", 128 * 1024, token);
        var catalog = new DhjWiiZoneLinks(install);
        var heads = new List<DhjWiiZoneLink>();
        var headKey = Key.HashLower("Head_Zone");
        foreach (var (field, value) in script.RequireGlobal("SkateZones").Fields())
        {
            token.ThrowIfCancellationRequested();
            if (value is not { Kind: QbTokenType.StartStruct } row)
            {
                throw script.Bad("Expected a named Wii zone structure.");
            }
            var index = row.Require("name").Key;
            if (index >= text.Length || !DhjWiiZoneSection.IsZone(text[index]))
            {
                throw script.Bad("The Wii zone has an invalid name in the original text dictionary.");
            }
            // Three non-course zones use a single bare (0, 0) payload for their empty array.
            var elements = row.Require("zones").Elements().ToArray();
            uint[] links = elements is [{ Kind: QbTokenType.Pair } empty] && empty.Pair == System.Numerics.Vector2.Zero
                ? [] : elements.Select(static item => item.Key).ToArray();
            var node = new DhjWiiZoneLink(field.Key, text[index], Array.AsReadOnly(links));
            if (links.Distinct().Count() != links.Length || !catalog._nodes.TryAdd(node.NodeChecksum, node))
            {
                throw script.Bad("The Wii zone graph has duplicate nodes or links.");
            }
            if (node.Links.Count > 0 && row.Fields().Any(flag => flag.Key.Key == headKey && flag.Data is null))
            {
                heads.Add(node);
            }
        }
        foreach (var node in catalog._nodes.Values)
        {
            token.ThrowIfCancellationRequested();
            if (node.Links.Any(key => !catalog._nodes.ContainsKey(key)))
            {
                throw script.Bad("A Wii zone link has no original destination.");
            }
        }
        catalog.HeadZones = heads.AsReadOnly();
        return catalog;
    }

    /// <summary>Enumerates reachable node identities breadth-first, visiting each node's original links in order.</summary>
    internal IReadOnlyList<DhjWiiZoneLink> Reachable(DhjWiiGhostCourse course, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var id = Key.HashLower(course.Zone);
        if (!_nodes.TryGetValue(id, out var head) || !head.Zone.Equals(course.Zone, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(DhjWiiZoneSection.ResolvePackage(_install, head.Zone, token), course.PackagePath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            throw new InvalidDataException("The selected course does not own a headzone in this Wii installation.");
        }
        var visited = new HashSet<uint> { id };
        var nodes = new List<DhjWiiZoneLink> { head };
        for (var i = 0; i < nodes.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            foreach (var target in nodes[i].Links)
            {
                if (visited.Add(target))
                {
                    nodes.Add(_nodes[target]);
                }
            }
        }
        return nodes.AsReadOnly();
    }

    internal DhjWiiZoneSection OpenSection(DhjWiiZoneLink node, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!_nodes.TryGetValue(node.NodeChecksum, out var owned) || !ReferenceEquals(node, owned))
        {
            throw new InvalidDataException("The Wii section must come from this zone graph.");
        }
        return DhjWiiZoneSection.Open(_install, node.Zone, token);
    }
}
