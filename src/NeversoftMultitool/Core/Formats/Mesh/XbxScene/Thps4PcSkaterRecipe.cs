// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using QbValue = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Resolves the installed roster, selected CAS parts, deck replacement and a skater's own shop idle.</summary>
internal static class Thps4PcSkaterRecipe
{
    internal sealed record Profile(uint Key, string Id, string DisplayName, uint Appearance, bool IsSecret, bool Flipped);
    internal sealed record Artwork(string ReplaceTexture, string ImageStem);
    internal sealed record MeshPart(string Slot, string Stem);
    internal sealed record PartArtwork(string Slot, string ReplaceTexture, string ImageStem);
    internal sealed record Outfit(IReadOnlyList<MeshPart> Parts, Artwork? Deck, Artwork? Griptape, uint? BodyShape,
        IReadOnlyList<PartArtwork> PartArtwork);
    internal sealed record ShopClip(string Name, string Stem, bool Flipped);
    internal sealed record Motion(string IdleName, string IdleStem, string DefaultStem, string Skeleton, bool Flipped,
        uint? PropSetup = null)
    {
        internal IReadOnlyList<ShopClip> ShopClips { get; init; } = [];
    }

    internal static IReadOnlyList<Profile> FindProfiles(Thps3ProQb source, CancellationToken token)
    {
        var profiles = new List<Profile>();
        var seen = new HashSet<uint>();
        var ambiguous = new HashSet<uint>();
        foreach (var row in source.RequireGlobal("master_skater_list").Elements())
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != QbTokenType.StartStruct || row.Field("name") is not { Kind: QbTokenType.Name } name)
            {
                continue;
            }

            if (!seen.Add(name.Key))
            {
                ambiguous.Add(name.Key);
            }

            var secret = row.Flag("is_secret");
            if ((secret || row.Flag("is_pro")) && row.Field("default_appearance") is { Kind: QbTokenType.Name } appearance &&
                row.Field("display_name") is { Kind: QbTokenType.String or QbTokenType.LocalString } display &&
                row.Field("stance") is { Kind: QbTokenType.Name } stance)
            {
                // Skate4.exe initializes the animation component's Flipped bit from !isGoofy when it loads the profile.
                var flipped = stance.Key == QbChecksum.HashLower("regular");
                if (flipped || stance.Key == QbChecksum.HashLower("goofy"))
                {
                    profiles.Add(new Profile(name.Key, name.Name.ToLowerInvariant(), display.Text, appearance.Key, secret, flipped));
                }
            }
        }
        return profiles.Where(profile => !ambiguous.Contains(profile.Key)).ToArray();
    }

    internal static Outfit? ReadOutfit(Profile profile, Func<string, Thps3ProQb> readScript, CancellationToken token)
    {
        var parts = readScript("cas_skater_m.qb");
        if (parts.Global(profile.Appearance) is not { } appearance)
        {
            return null;
        }

        var dressed = Thps4PcStockParts.Read(profile, appearance, readScript, token);
        if (dressed is null)
        {
            return null;
        }

        Artwork? deckArt = null;
        if (appearance.Field("deck_graphic").HasValue)
        {
            var decks = readScript("decks.qb");
            var deck = Option(decks, appearance, "deck_graphic", token);
            if (deck.Require("skater").Key != profile.Key ||
                (deckArt = ReadArtwork(decks, deck, "common_deck_graphic_params")) == null)
            {
                return null;
            }
        }
        var hasGrip = appearance.Field("griptape").HasValue;
        if (hasGrip && dressed.Board.Flag("no_griptape"))
        {
            return null;
        }

        Artwork? griptape = null;
        if (hasGrip)
        {
            var decks = readScript("decks.qb");
            griptape = ReadArtwork(decks, Option(decks, appearance, "griptape", token), "common_griptape_params");
            if (griptape is null)
            {
                return null;
            }
        }
        return new Outfit(dressed.Parts, deckArt, griptape, appearance.Field("body_shape")?.Key, dressed.Artwork);
    }

    private static Artwork? ReadArtwork(Thps3ProQb decks, QbValue option, string parameterName)
    {
        if (!option.Flag(parameterName)) return null;
        var replacement = decks.RequireGlobal(parameterName);
        var image = option.Require("with").Text.Replace('\\', '/');
        if (replacement.Require("in").Key != QbChecksum.HashLower("board") ||
            !image.StartsWith("textures/boards/", StringComparison.OrdinalIgnoreCase)) return null;
        return new Artwork(replacement.Require("replace").Text, image);
    }

    internal static QbValue Option(Thps3ProQb source, QbValue appearance, string slot, CancellationToken token)
    {
        var id = appearance.Require(slot).Require("desc_id").Key;
        QbValue? found = null;
        foreach (var row in source.RequireGlobal(slot).Elements())
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != QbTokenType.StartStruct || row.Field("desc_id") is not { } desc || desc.Key != id)
            {
                continue;
            }

            if (found != null)
            {
                throw source.Bad($"Ambiguous option for '{slot}'.");
            }

            found = row;
        }
        return found ?? throw source.Bad($"Unresolved appearance option for '{slot}'.");
    }

    internal static Motion? ReadMotion(Profile profile, Thps3ProQb shop, Thps3ProQb animations, Thps3ProQb skeletons,
        CancellationToken token, bool requiresShopShoes = false)
    {
        if (shop.Function(QbChecksum.HashLower("SkateshopAI")) is not { } ai ||
            requiresShopShoes && !ShopEnablesShoes(ai.Span, profile.Key, token))
        {
            return null;
        }

        if (Thps4PcShopIdle.Select(ai, profile, out var bodyClips, token) is not { } clip)
        {
            return null;
        }

        var idle = RegisteredAnimation(animations, "animload_skateshop", clip.Key, "anims/skateshop/", token);
        var bind = RegisteredAnimation(animations, "animload_human", QbChecksum.HashLower("default"), "anims/", token);
        if (idle is null || bind is null)
        {
            return null;
        }

        var skeleton = RegisteredSkeleton(skeletons, QbChecksum.HashLower("human"), token);
        if (skeleton is null)
        {
            return null;
        }

        var selectable = new List<ShopClip>(bodyClips.Count);
        foreach (var choice in bodyClips)
        {
            var stem = choice.Key == clip.Key ? idle :
                RegisteredAnimation(animations, "animload_skateshop", choice.Key, "anims/skateshop/", token);
            if (stem is not null)
            {
                selectable.Add(new ShopClip(animations.ResolveName(choice.Key), stem, choice.Flipped));
            }
        }

        return new Motion(animations.ResolveName(clip.Key), idle, bind, skeleton, clip.Flipped, clip.PropSetup)
        {
            ShopClips = selectable.AsReadOnly()
        };
    }

    internal static string? RegisteredSkeleton(Thps3ProQb skeletons, uint key, CancellationToken token)
    {
        if (skeletons.Function(QbChecksum.HashLower("skeletonload_all")) is not { } rigs)
        {
            return null;
        }

        string? skeleton = null;
        var commands = rigs.Span;
        for (var i = 0; i + 4 < commands.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!Thps3ProQb.Named(commands[i], "LoadSkeleton") ||
                !Thps3ProQb.Assigns(commands, i + 1, "name", QbTokenType.String) ||
                commands[i + 4].Type != QbTokenType.Name || commands[i + 4].NameChecksum != key)
            {
                continue;
            }

            if (skeleton != null || commands[i + 3].StringValue is not { } path ||
                ResourceStem(path, "skeletons/", ".ske") is null)
            {
                return null;
            }

            skeleton = path;
        }
        return skeleton;
    }

    internal static string? RegisteredAnimation(Thps3ProQb animations, string function, uint clip, string root,
        CancellationToken token)
    {
        if (animations.Function(QbChecksum.HashLower(function)) is not { } load) return null;
        var tokens = load.Span;
        string? stem = null;
        for (var i = 0; i + 6 < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!Thps3ProQb.Named(tokens[i], "LoadAnim") ||
                !Thps3ProQb.Assigns(tokens, i + 1, "name", QbTokenType.String) ||
                !Thps3ProQb.Assigns(tokens, i + 4, "descChecksum", QbTokenType.Name) ||
                tokens[i + 6].NameChecksum != clip) continue;
            if (stem != null || tokens[i + 3].StringValue is not { } path) return null;
            stem = ResourceStem(path, root, ".ska");
            if (stem is null) return null;
        }
        return stem;
    }

    private static bool ShopEnablesShoes(ReadOnlySpan<QbToken> tokens, uint actor, CancellationToken token)
    {
        // SkaterInit turns Jenna's shoe atomic off. The shop switches it on in the guard for her profile.
        for (var i = 0; i + 6 < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (tokens[i].Type != QbTokenType.KeywordIf || tokens[i + 1].Type != QbTokenType.OpenParenth ||
                tokens[i + 2].Type != QbTokenType.Arg || !Thps3ProQb.Assigns(tokens, i + 3, "name", QbTokenType.Name) ||
                tokens[i + 5].NameChecksum != actor || tokens[i + 6].Type != QbTokenType.CloseParenth) continue;
            var command = i + 7;
            if (command + 1 < tokens.Length && Thps3ProQb.Named(tokens[command], "printf") &&
                tokens[command + 1].Type == QbTokenType.String) command += 2;
            if (command + 2 < tokens.Length && Thps3ProQb.Named(tokens[command], "SwitchOnAtomic") &&
                Thps3ProQb.Named(tokens[command + 1], "shoes") && tokens[command + 2].Type == QbTokenType.KeywordEndIf)
                return true;
        }
        return false;
    }

    internal static bool InitDisablesShoes(Thps3ProQb tricks, uint actor, CancellationToken token)
    {
        if (tricks.Function(QbChecksum.HashLower("SkaterInit")) is not { } init)
        {
            throw tricks.Bad("Missing SkaterInit.");
        }

        var tokens = init.Span;
        for (var i = 0; i + 5 < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (tokens[i].Type == QbTokenType.KeywordIf && Thps3ProQb.Named(tokens[i + 1], "SkaterIsNamed") &&
                tokens[i + 2].Type == QbTokenType.Name && tokens[i + 2].NameChecksum == actor &&
                Thps3ProQb.Named(tokens[i + 3], "SwitchOffAtomic") && Thps3ProQb.Named(tokens[i + 4], "shoes") &&
                tokens[i + 5].Type == QbTokenType.KeywordEndIf)
            {
                return true;
            }
        }
        return false;
    }

    internal static string? ResourceStem(string path, string root, string suffix)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
               normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? normalized[..^suffix.Length] : null;
    }
}
