// SPDX-License-Identifier: 0BSD
using System.Collections.ObjectModel;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Complete, named skater appearances supported from one THPS4 Windows installation.</summary>
internal sealed class Thps4PcSkaterCatalog
{
    private const string Profile = "skater_profile.qb";
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    internal sealed record Part(string Slot, string SkinPath, string TexturePath, string CasPath);
    internal sealed record Artwork(string Slot, string ReplaceTexture, string RelativeImagePath, string ImagePath, uint TextureChecksum);
    internal sealed record ShopClip(string Name, string Path, bool Flipped);

    internal sealed record Entry(string Id, string DisplayName, IReadOnlyList<Part> Parts, Thps4PcCasOutfit CasOutfit,
        string SkeletonPath, string DefaultPosePath, string IdlePath,
        string IdleName, IReadOnlyList<Artwork> Artwork, Artwork? Deck, Artwork? Griptape,
        Thps4PcSkaterBodyShape? BodyShape, string RotationTablePath,
        string TranslationTablePath, bool Flipped, Thps4PcShopPropRecipe? Prop = null)
    {
        internal IReadOnlyList<ShopClip> ShopClips { get; init; } = [];
        internal ShopClip? FindShopClip(string name) =>
            Prop is null ? ShopClips.FirstOrDefault(clip => Names.Equals(clip.Name, name)) : null;

        internal string?[] ShopClipInputs(string? profilePath, ShopClip clip) =>
        [
            profilePath, clip.Path, SkeletonPath, DefaultPosePath, RotationTablePath, TranslationTablePath,
            .. Parts.SelectMany(static part => new[] { part.SkinPath, part.TexturePath, part.CasPath }),
            .. Artwork.Select(static art => art.ImagePath)
        ];

        internal string BodyPath => Parts[0].SkinPath;
        internal string BodyTexturePath => Parts[0].TexturePath;
        internal string BoardPath => Parts[^1].SkinPath;
        internal string BoardTexturePath => Parts[^1].TexturePath;
        internal string? DeckImagePath => Deck?.ImagePath;
        internal uint? DeckTextureChecksum => Deck?.TextureChecksum;
        internal string? GriptapeImagePath => Griptape?.ImagePath;
        internal uint? GriptapeTextureChecksum => Griptape?.TextureChecksum;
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
        var paths = new Dictionary<string, string>(Names);
        string RequireFile(string relative)
        {
            token.ThrowIfCancellationRequested();
            if (paths.TryGetValue(relative, out var path))
            {
                return path;
            }

            path = FileSystemAssetSource.FindRelativeFile(data, relative) ?? Thps4PcSkaterArtwork.FindDiscAlias(data, relative) ??
                   throw new InvalidDataException($"Missing or ambiguous THPS4 Windows skater source '{relative}'.");
            paths.Add(relative, path);
            return path;
        }

        var scripts = new Dictionary<string, Thps3ProQb>(Names);
        Thps3ProQb ReadScript(string name)
        {
            token.ThrowIfCancellationRequested();
            if (scripts.TryGetValue(name, out var cached))
            {
                return cached;
            }

            var path = name == Profile ? profile : RequireFile("scripts/" + name);
            using var stream = File.OpenRead(path);
            var script = new Thps3ProQb(QbFile.Parse(stream, name, token), token);
            scripts.Add(name, script);
            return script;
        }

        var entries = new List<Entry>();
        var artwork = new Thps4PcSkaterArtwork(RequireFile);
        foreach (var roster in Thps4PcSkaterRecipe.FindProfiles(ReadScript(Profile), token))
        {
            try
            {
                if (ReadEntry(roster, RequireFile, ReadScript, artwork, token) is { } entry)
                {
                    entries.Add(entry);
                }
            }
            catch (Exception error) when (IsSourceError(error))
            {
                // An incomplete character's files do not invalidate other rows in the same installation.
            }
        }
        return entries;
    }

    private static Entry? ReadEntry(Thps4PcSkaterRecipe.Profile roster, Func<string, string> requireFile,
        Func<string, Thps3ProQb> readScript, Thps4PcSkaterArtwork artwork, CancellationToken token)
    {
        var outfit = Thps4PcSkaterRecipe.ReadOutfit(roster, readScript, token);
        if (outfit is null)
        {
            return null;
        }

        var needsShopShoes = outfit.Parts.Any(part => part.Slot == "shoes") &&
                             Thps4PcSkaterRecipe.InitDisablesShoes(readScript("tricks.qb"), roster.Key, token);
        var motion = Thps4PcSkaterRecipe.ReadMotion(roster, readScript("skateshop.qb"),
            readScript("allanims.qb"), readScript("skeleton.qb"), token, needsShopShoes);
        if (motion is null)
        {
            return null;
        }

        var parts = outfit.Parts.Select(part => new Part(part.Slot, requireFile(Thps4PcDatName.SpellPath(part.Stem, "skin")),
            requireFile(Thps4PcDatName.SpellPath(part.Stem, "tex")), requireFile(Thps4PcDatName.SpellPath(part.Stem, "cas")))).ToArray();
        var cas = Thps4PcCasOutfit.Read(parts.Select(part => part.CasPath), token);
        var partsBySlot = new Dictionary<string, Part>(Names);
        foreach (var part in parts)
        {
            if (!partsBySlot.TryAdd(part.Slot, part))
            {
                return null;
            }
        }

        var selected = new List<Artwork>();
        foreach (var swap in outfit.PartArtwork)
        {
            if (!partsBySlot.TryGetValue(swap.Slot, out var part))
            {
                return null;
            }

            if (artwork.Resolve(part, swap.ReplaceTexture, swap.ImageStem, token) is { } replacement)
            {
                selected.Add(replacement);
            }
        }
        Artwork? BoardArt(Thps4PcSkaterRecipe.Artwork? swap)
        {
            if (swap is null)
            {
                return null;
            }

            var resolved = artwork.Resolve(partsBySlot["board"], swap.ReplaceTexture, swap.ImageStem, token);
            if (resolved != null)
            {
                selected.Add(resolved);
            }

            return resolved;
        }
        var deck = BoardArt(outfit.Deck);
        var grip = BoardArt(outfit.Griptape);
        if (deck != null && grip?.TextureChecksum == deck.TextureChecksum)
        {
            return null;
        }

        var shape = outfit.BodyShape is { } key ? Thps4PcSkaterBodyShape.Read(readScript("scaling.qb"), key, token) : null;
        var idlePath = requireFile(motion.IdleStem + "ska.dat");
        return new Entry(roster.Id, roster.DisplayName, Array.AsReadOnly(parts), cas,
            requireFile(motion.Skeleton), requireFile(motion.DefaultStem + "ska.dat"),
            idlePath, motion.IdleName,
            selected.AsReadOnly(), deck, grip, shape, requireFile("anims/standardkeyQ.bin"), requireFile("anims/standardkeyT.bin"),
            motion.Flipped, Thps4PcShopPropRecipe.Read(motion, readScript, requireFile, token))
        {
            ShopClips = ResolveShopClips(motion.ShopClips, requireFile, token)
        };
    }

    private static ReadOnlyCollection<ShopClip> ResolveShopClips(IReadOnlyList<Thps4PcSkaterRecipe.ShopClip> clips,
        Func<string, string> requireFile, CancellationToken token)
    {
        var resolved = new List<ShopClip>(clips.Count);
        foreach (var clip in clips)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                resolved.Add(new ShopClip(clip.Name, requireFile(clip.Stem + "ska.dat"), clip.Flipped));
            }
            catch (Exception error) when (IsSourceError(error))
            {
                // A missing additional clip does not invalidate the original preview.
            }
        }
        return resolved.AsReadOnly();
    }
}
