// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Animation;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Reads the source-declared THUG2 outfit and motion from one install, retaining only selected members.</summary>
internal static class Thug2XbxSkaterAssets
{
    internal sealed record Asset(string Path, string Source, byte[] Bytes);
    internal sealed record Part(Asset Skin, Asset Texture, Asset? Cas);
    internal sealed record Inputs(Part Body, Part Board, Asset? Deck, Asset? Grip, Asset Skeleton,
        Asset Idle, string IdleName, SkaCompressTable Table);

    private sealed record Member(string Path, string? Package);
    private sealed record PartMembers(Member Skin, Member Texture, Member Cas);
    private const string Parts = "skaterparts";
    private const string TempParts = "skaterparts_temp";
    private const string Tables = "Bits";

    internal static Inputs Read(Thug2XbxSkaterCatalog catalog, string bodyMesh, string boardMesh,
        string? deckImage, string? gripImage, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        token.ThrowIfCancellationRequested();
        var motion = Thug2XbxShopMotion.Read(catalog, token);
        var body = DescribePart(bodyMesh);
        var board = DescribePart(boardMesh);
        var deck = DescribeImage(deckImage);
        var grip = DescribeImage(gripImage);
        var rig = new Member(PlatformPath(motion.RigPath, "skeletons/", ".ske"), "skeletons");
        var clip = new Member(PlatformPath(motion.ClipPath, "anims/", ".ska"), "anims");
        var rotations = new Member("anims/standardkeyQ.bin", Tables);
        var translations = new Member("anims/standardkeyT.bin", Tables);

        Member?[] inputs = [body.Skin, body.Texture, body.Cas, board.Skin, board.Texture, board.Cas,
            deck, grip, rig, clip, rotations, translations];
        var assets = new Dictionary<Member, Asset>();
        foreach (var group in inputs.OfType<Member>().Distinct().GroupBy(member => member.Package))
        {
            ReadGroup(catalog, group.Key, group, assets, token);
        }
        var table = SkaCompressTable.TryLoad(assets[rotations].Bytes, assets[translations].Bytes)
            ?? throw new InvalidDataException("The THUG2 shop idle compression tables are malformed.");
        return new Inputs(new Part(assets[body.Skin], assets[body.Texture], assets[body.Cas]),
            new Part(assets[board.Skin], assets[board.Texture], assets[board.Cas]),
            deck is null ? null : assets[deck], grip is null ? null : assets[grip],
            assets[rig], assets[clip], motion.ClipName, table);
    }

    private static PartMembers DescribePart(string declaration)
    {
        var skin = PlatformPath(declaration, "models/", ".skin");
        var stem = skin[..^".skin.xbx".Length];
        // LoadSkaterParts loads skaterparts and skaterparts_temp on Xbox. Its skaterparts_secret branch is GameCube-only.
        // The shop's ped-derived body and board files are native loose members on Xbox.
        var group = stem.Split('/')[1].ToLowerInvariant() switch
        {
            "skater_pro" or "skater_secret" => TempParts,
            "skater_male" => Parts,
            "peds" or "ped_male" => null,
            _ => throw new InvalidDataException($"Unknown THUG2 shop mesh owner for '{declaration}'.")
        };
        return new PartMembers(new Member(skin, group), new Member(stem + ".tex.xbx", group),
            new Member(stem + ".cas.xbx", group is null ? null : "casfiles"));
    }

    private static Member? DescribeImage(string? image)
    {
        if (image is null)
        {
            return null;
        }
        var normalized = AssetSource.NormalizeRelativeCompanionPath(image);
        if (normalized is null || !normalized.StartsWith("textures/boards/", StringComparison.OrdinalIgnoreCase)
            || Path.HasExtension(normalized))
        {
            throw new InvalidDataException($"Invalid THUG2 board image declaration '{image}'.");
        }
        return new Member(normalized + ".img.xbx", Parts);
    }

    private static string PlatformPath(string declaration, string root, string extension)
    {
        if (AssetSource.NormalizeRelativeCompanionPath(declaration) is not { } path
            || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"Invalid THUG2 shop asset declaration '{declaration}'.");
        }
        return path + ".xbx";
    }

    private static void ReadGroup(Thug2XbxSkaterCatalog catalog, string? package, IEnumerable<Member> members,
        Dictionary<Member, Asset> result, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (package is null || (catalog.SourceLayout == Thug2XbxSkaterCatalog.Layout.Loose && package != Tables))
        {
            ReadFiles(catalog.DataDirectory, "", members, result, token);
            return;
        }

        // Original Windows installs may expose the compression pair directly or retain it in Bits.prx.
        if (catalog.SourceLayout == Thug2XbxSkaterCatalog.Layout.Loose
            && members.Any(member => FileSystemAssetSource.FindRelativeFile(catalog.DataDirectory, member.Path) is not null))
        {
            ReadFiles(catalog.DataDirectory, "", members, result, token);
            return;
        }

        var prefix = "pre/" + package + "/";
        if (catalog.SourceLayout == Thug2XbxSkaterCatalog.Layout.ExtractedPre ||
            (catalog.SourceLayout == Thug2XbxSkaterCatalog.Layout.Loose && members.Any(member =>
                FileSystemAssetSource.FindRelativeFile(catalog.DataDirectory, prefix + member.Path) is not null)))
        {
            ReadFiles(catalog.DataDirectory, prefix, members, result, token);
            return;
        }
        var path = FileSystemAssetSource.FindRelativeFile(catalog.DataDirectory, "pre/" + package + ".prx");
        if (path is null || Thug2XbxPrxPackage.Read(path, backend =>
            {
                foreach (var member in members)
                {
                    token.ThrowIfCancellationRequested();
                    var source = Thug2XbxPackedParkCatalog.Unique(backend, member.Path, token)
                        ?? throw Missing(member.Path, path);
                    result.Add(member, new Asset(member.Path, source.DisplayName, source.ReadBytes()));
                }
                return result;
            }, token) is null)
        {
            throw Missing(package + ".prx", catalog.DataDirectory);
        }
    }

    private static void ReadFiles(string root, string prefix, IEnumerable<Member> members, Dictionary<Member, Asset> result,
        CancellationToken token)
    {
        foreach (var member in members)
        {
            token.ThrowIfCancellationRequested();
            var path = FileSystemAssetSource.FindRelativeFile(root, prefix + member.Path) ?? throw Missing(prefix + member.Path, root);
            result.Add(member, new Asset(member.Path, path, File.ReadAllBytes(path)));
        }
    }

    private static InvalidDataException Missing(string path, string owner) =>
        new($"Missing or ambiguous THUG2 shop asset '{path}' under '{owner}'.");
}
