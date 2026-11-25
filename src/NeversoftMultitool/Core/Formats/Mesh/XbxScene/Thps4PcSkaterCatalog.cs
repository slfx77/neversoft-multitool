// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Complete, named skater appearances supported from one THPS4 Windows installation.</summary>
internal sealed class Thps4PcSkaterCatalog
{
    private const string Profile = "skater_profile.qb";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Part(string Slot, string SkinPath, string TexturePath, string CasPath);

    internal sealed record Entry(string Id, string DisplayName, IReadOnlyList<Part> Parts, Thps4PcCasOutfit CasOutfit,
        string SkeletonPath, string DefaultPosePath, string IdlePath,
        string IdleName, string? DeckImagePath, uint? DeckTextureChecksum, string? GriptapeImagePath,
        uint? GriptapeTextureChecksum, Thps4PcSkaterBodyShape? BodyShape, string RotationTablePath,
        string TranslationTablePath)
    {
        internal string BodyPath => Parts[0].SkinPath;
        internal string BodyTexturePath => Parts[0].TexturePath;
        internal string BoardPath => Parts[^1].SkinPath;
        internal string BoardTexturePath => Parts[^1].TexturePath;
        internal uint RemovalMask => CasOutfit.RemovalMask;
    }

    internal string ProfilePath { get; }
    internal IReadOnlyList<Entry> Entries { get; }

    private Thps4PcSkaterCatalog(string profilePath, IReadOnlyList<Entry> entries) =>
        (ProfilePath, Entries) = (profilePath, entries);

    /// <summary>Recognizes the installation without decoding any script or game asset.</summary>
    internal static string? FindProfilePath(string input, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(input)) return null;
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        var name = Path.GetFileName(path);
        if (File.Exists(path))
        {
            var directory = Path.GetDirectoryName(path)!;
            if (Names.Equals(name, "Skate4.exe")) return FromGame(directory);
            if (!Names.Equals(name, Profile) || Directory.GetParent(directory)?.Parent is not { } game) return null;
            var profile = FromGame(game.FullName);
            return Names.Equals(path, profile) ? profile : null;
        }
        if (!Directory.Exists(path)) return null;
        if (Names.Equals(name, "data") && Directory.GetParent(path) is { } parent) return FromGame(parent.FullName);
        var direct = FromGame(path);
        var nestedExecutable = FileSystemAssetSource.FindRelativeFile(path, "Game/Skate4.exe");
        var nested = nestedExecutable is null ? null : FromGame(Path.GetDirectoryName(nestedExecutable)!);
        return direct != null && nested != null ? null : direct ?? nested;
    }

    private static string? FromGame(string game) =>
        FileSystemAssetSource.FindRelativeFile(game, "Skate4.exe") is null ? null :
            FileSystemAssetSource.FindRelativeFile(game, "data/scripts/" + Profile);

    /// <summary>Returns null for other installs, or the complete supported rows in this install's roster order.</summary>
    internal static Thps4PcSkaterCatalog? Find(string input, CancellationToken token = default)
    {
        var profile = FindProfilePath(input, token);
        if (profile is null) return null;
        try
        {
            var data = Directory.GetParent(Path.GetDirectoryName(profile)!)!.FullName;
            return new Thps4PcSkaterCatalog(profile, ReadEntries(data, profile, token));
        }
        catch (Exception error) when (IsSourceError(error))
        {
            return new Thps4PcSkaterCatalog(profile, []);
        }
    }

    private static bool IsSourceError(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or ArgumentException or OverflowException or NotSupportedException;

    private static List<Entry> ReadEntries(string data, string profile, CancellationToken token)
    {
        string RequireFile(string relative)
        {
            token.ThrowIfCancellationRequested();
            return FileSystemAssetSource.FindRelativeFile(data, relative) ??
                   throw new InvalidDataException($"Missing or ambiguous THPS4 Windows skater source '{relative}'.");
        }

        var scripts = new Dictionary<string, Thps3ProQb>(Names);
        Thps3ProQb ReadScript(string name)
        {
            token.ThrowIfCancellationRequested();
            if (scripts.TryGetValue(name, out var cached)) return cached;
            var path = name == Profile ? profile : RequireFile("scripts/" + name);
            using var stream = File.OpenRead(path);
            var script = new Thps3ProQb(QbFile.Parse(stream, name, token, QbDialect.Thps4), token);
            scripts.Add(name, script);
            return script;
        }

        var entries = new List<Entry>();
        foreach (var roster in Thps4PcSkaterRecipe.FindProfiles(ReadScript(Profile), token))
        {
            try
            {
                if (ReadEntry(roster, RequireFile, ReadScript, token) is { } entry) entries.Add(entry);
            }
            catch (Exception error) when (IsSourceError(error))
            {
                // An incomplete character's files do not invalidate other rows in the same installation.
            }
        }
        return entries;
    }

    private static Entry? ReadEntry(Thps4PcSkaterRecipe.Profile roster, Func<string, string> requireFile,
        Func<string, Thps3ProQb> readScript, CancellationToken token)
    {
        var outfit = Thps4PcSkaterRecipe.ReadOutfit(roster, readScript, token);
        if (outfit is null) return null;
        var motion = Thps4PcSkaterRecipe.ReadMotion(roster, readScript("skateshop.qb"),
            readScript("allanims.qb"), readScript("skeleton.qb"), token, outfit.Parts.Any(part => part.Slot == "shoes"));
        if (motion is null) return null;
        var parts = outfit.Parts.Select(part => new Part(part.Slot, requireFile(part.Stem + "skin.dat"),
            requireFile(part.Stem + "tex.dat"), requireFile(part.Stem + "cas.dat"))).ToArray();
        var cas = Thps4PcCasOutfit.Read(parts.Select(part => part.CasPath), token);
        var targets = FindArtworkTargets(parts[^1], outfit, token);
        if (targets is null) return null;
        var shape = outfit.BodyShape is { } key ? Thps4PcSkaterBodyShape.Read(readScript("scaling.qb"), key, token) : null;
        return new Entry(roster.Id, roster.DisplayName, Array.AsReadOnly(parts), cas,
            requireFile(motion.Skeleton), requireFile(motion.DefaultStem + "ska.dat"),
            requireFile(motion.IdleStem + "ska.dat"), motion.IdleName,
            outfit.Deck is { } deck ? requireFile(deck.ImageStem + "img.dat") : null,
            targets.Value.Deck, outfit.Griptape is { } grip ? requireFile(grip.ImageStem + "img.dat") : null,
            targets.Value.Grip, shape, requireFile("anims/standardkeyQ.bin"), requireFile("anims/standardkeyT.bin"));
    }

    private static (uint? Deck, uint? Grip)? FindArtworkTargets(Part board,
        Thps4PcSkaterRecipe.Outfit outfit, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (outfit.Deck is null && outfit.Griptape is null) return (null, null);
        var scene = Thps4PcDatSceneFile.Parse(board.SkinPath);
        var used = scene.Materials.SelectMany(material => material.Passes).Select(pass => pass.TextureChecksum).ToHashSet();
        token.ThrowIfCancellationRequested();
        var dictionary = Thps4PcDatTextureFile.Parse(board.TexturePath);
        if (!dictionary.Success) return null;
        var keys = dictionary.Textures.CountBy(texture => texture.Checksum).ToDictionary();
        var deck = outfit.Deck is { } selected ? FindTexture(selected.ReplaceTexture, keys, used) : null;
        var grip = outfit.Griptape is { } artwork ? FindTexture(artwork.ReplaceTexture, keys, used) : null;
        return (outfit.Deck is null || deck.HasValue) && (outfit.Griptape is null || grip.HasValue && deck != grip)
            ? (deck, grip) : null;
    }

    private static uint? FindTexture(string name, Dictionary<uint, int> keys, HashSet<uint> used)
    {
        if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
        // CTexDict::get_source_texture tries each converted texture-key multiple, then the generated MIP name.
        // Retain the first actual texture owner in that order. Multiple board materials may share it.
        ReadOnlySpan<uint> multipliers = [2, 3, 4, 6, 12, 8, 24];
        foreach (var spelling in new[] { name, name[..^4] + "_auto32m0.png" })
        {
            var hash = QbChecksum.HashLower(spelling);
            foreach (var multiplier in multipliers)
            {
                var checksum = unchecked(hash * multiplier);
                if (keys.TryGetValue(checksum, out var owners)) return owners == 1 && used.Contains(checksum) ? checksum : null;
            }
        }
        return null;
    }
}
