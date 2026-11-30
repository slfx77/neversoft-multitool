using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Core.Formats.Mesh.Nds;

/// <summary>Builds named skateparks from renderable pieces in the same cartridge GOB.</summary>
internal static class NdsLevelCatalog
{
    internal readonly record struct Geometry(int Joints, int Groups, int Triangles);
    internal sealed record Piece(ArchiveAssetSource Source, string Name, int Groups, int Triangles);
    internal sealed record Level(uint SetId, string Name, ArchiveAssetSource Source, int Pieces, int Groups, int Triangles);

    internal static Geometry? ReadGeometry(AssetSource source)
    {
        var data = source.ReadBytes();
        if (!NdsGeometryFile.TryParseValidated(data, out var geometry)) return null;
        var groups = NdsGxInterpreter.Run(data, geometry);
        var triangles = groups.Sum(group => group.Indices.Count / 3);
        return triangles > 0 ? new Geometry(geometry.JointCount, groups.Count, triangles) : null;
    }

    /// <summary>Folder scans add only whole parks; separately extracted model pieces keep their own rows.</summary>
    internal static IEnumerable<Level> ReadCartridge(ArchiveAssetBackend cart, ExploreSourceLifetime owner,
        CancellationToken token, string? selectedName = null, ArchiveAssetBackend? openedMainGob = null)
    {
        if (cart.Type != ArchiveAssetType.Nds) yield break;
        foreach (var entry in cart.Entries)
        {
            token.ThrowIfCancellationRequested();
            if (!entry.Name.EndsWith(".gob", StringComparison.OrdinalIgnoreCase)) continue;
            var gob = openedMainGob is not null && ReferenceEquals(openedMainGob.FileSystem.Parent, cart.FileSystem) &&
                      openedMainGob.DisplayPath == $"{cart.DisplayPath}::{entry.FullName}"
                ? openedMainGob : owner.OpenNested(cart, entry, token);
            if (gob is not { Type: ArchiveAssetType.Gob }) continue;
            var sets = NdsLevelComposer.GroupSets(gob.FileSystem, token);
            if (sets.Count == 0) continue;
            var naming = NdsModelNaming.For(gob.FileSystem);
            foreach (var (set, members) in sets)
            {
                token.ThrowIfCancellationRequested();
                if (members.Count < 2 || !naming.Sets.TryGetValue(set, out var name) || !NdsSetNames.IsLevel(name) ||
                    selectedName is not null && !MatchesName(name, selectedName))
                    continue;
                var pieces = new List<Piece>(members.Count);
                foreach (var (id, member) in members)
                {
                    token.ThrowIfCancellationRequested();
                    var source = new ArchiveAssetSource(gob, member);
                    try
                    {
                        if (ReadGeometry(source) is { } measured)
                            pieces.Add(new Piece(source, naming.StemFor(set, id) ?? source.EntryName,
                                measured.Groups, measured.Triangles));
                    }
                    catch (Exception e) when (e is InvalidDataException or IOException or OverflowException)
                    {
                        // An unreadable piece is also omitted in the direct archive scanner.
                    }
                }
                if (Summarize(set, name, pieces) is { } level) yield return level;
            }
        }
    }

    internal static bool MatchesName(string setName, string selector)
    {
        const StringComparison comparison = StringComparison.OrdinalIgnoreCase;
        var display = NdsSetNames.DisplayName(setName);
        return string.Equals(setName, selector, comparison) || string.Equals(display, selector, comparison) ||
               display.StartsWith("Level_", comparison) && string.Equals(display[6..], selector, comparison);
    }

    /// <summary>Archive scans already measured the individual models; reconstruct their levels without reading twice.</summary>
    internal static IEnumerable<Level> FromScannedPieces(IEnumerable<Piece> pieces, CancellationToken token)
    {
        var groups = new Dictionary<(ArchiveAssetBackend Container, uint Set), List<Piece>>();
        foreach (var piece in pieces)
        {
            token.ThrowIfCancellationRequested();
            if (!NdsModelCompanions.TryReadSetIds(piece.Source, out var set, out _)) continue;
            var key = (piece.Source.Backend, set);
            if (!groups.TryGetValue(key, out var group)) groups.Add(key, group = []);
            group.Add(piece);
        }
        foreach (var ((gob, set), group) in groups)
        {
            token.ThrowIfCancellationRequested();
            if (group.Count >= 2 && NdsModelNaming.For(gob.FileSystem).Sets.TryGetValue(set, out var name) &&
                NdsSetNames.IsLevel(name) && Summarize(set, name, group) is { } level)
                yield return level;
        }
    }

    private static Level? Summarize(uint set, string name, IReadOnlyList<Piece> pieces)
    {
        if (pieces.Count < 2) return null;
        var first = pieces.OrderBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Source.Entry.FullName, StringComparer.Ordinal).First();
        return new(set, name, first.Source, pieces.Count, pieces.Sum(p => p.Groups), pieces.Sum(p => p.Triangles));
    }
}
