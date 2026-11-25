// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using QbValue = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Resolves the installed roster, selected CAS parts, deck replacement and a skater's own shop idle.</summary>
internal static class Thps4PcSkaterRecipe
{
    internal sealed record Profile(uint Key, string Id, string DisplayName, uint Appearance);
    internal sealed record Artwork(string ReplaceTexture, string ImageStem);
    internal sealed record Outfit(string BodyStem, string BoardStem, Artwork Deck, Artwork? Griptape, uint? BodyShape);
    internal sealed record Motion(string IdleName, string IdleStem, string DefaultStem, string Skeleton);

    internal static IReadOnlyList<Profile> FindProfiles(Thps3ProQb source, CancellationToken token)
    {
        var profiles = new List<Profile>();
        var seen = new HashSet<uint>();
        var ambiguous = new HashSet<uint>();
        foreach (var row in source.RequireGlobal("master_skater_list").Elements())
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != QbTokenType.StartStruct || row.Field("name") is not { Kind: QbTokenType.Name } name) continue;
            // The other stock actors still require clothing assembly or active CAS removals.
            if (name.Key != QbChecksum.HashLower("jango") && name.Key != QbChecksum.HashLower("eddie")) continue;
            if (!seen.Add(name.Key)) ambiguous.Add(name.Key);
            if (row.Flag("is_secret") && row.Field("default_appearance") is { Kind: QbTokenType.Name } appearance &&
                row.Field("display_name") is { Kind: QbTokenType.String or QbTokenType.LocalString } display)
                profiles.Add(new Profile(name.Key, name.Name.ToLowerInvariant(), display.Text, appearance.Key));
        }
        return profiles.Where(profile => !ambiguous.Contains(profile.Key)).ToArray();
    }

    internal static Outfit? ReadOutfit(Profile profile, Thps3ProQb parts, Thps3ProQb decks, CancellationToken token)
    {
        if (parts.Global(profile.Appearance) is not { } appearance) return null;
        // Every authored appearance slot must be present in the assembled actor.
        foreach (var (slot, selection) in appearance.Fields())
        {
            if (slot.Key == QbChecksum.HashLower("body_shape") && selection is { Kind: QbTokenType.Name }) continue;
            if (slot.Key != QbChecksum.HashLower("body") && slot.Key != QbChecksum.HashLower("board") &&
                slot.Key != QbChecksum.HashLower("deck_graphic") && slot.Key != QbChecksum.HashLower("griptape")) return null;
            if (selection is not { Kind: QbTokenType.StartStruct } value ||
                value.Fields().Any(field => field.Key.Key != QbChecksum.HashLower("desc_id"))) return null;
        }

        var body = Option(parts, appearance, "body", token);
        var board = Option(parts, appearance, "board", token);
        var deck = Option(decks, appearance, "deck_graphic", token);
        if (!body.Flag("no_scaling_allowed") || deck.Require("skater").Key != profile.Key) return null;
        var deckArt = ReadArtwork(decks, deck, "common_deck_graphic_params");
        var hasGrip = appearance.Field("griptape").HasValue;
        var shape = appearance.Field("body_shape")?.Key;
        var isEddie = profile.Key == QbChecksum.HashLower("eddie");
        if (deckArt is null || board.Flag("no_griptape") == hasGrip || hasGrip != isEddie || shape.HasValue != isEddie)
            return null;
        var griptape = hasGrip
            ? ReadArtwork(decks, Option(decks, appearance, "griptape", token), "common_griptape_params")
            : null;
        if (hasGrip && griptape is null) return null;
        var bodyStem = ResourceStem(body.Require("mesh").Text, "models/", ".skin");
        var boardStem = ResourceStem(board.Require("mesh").Text, "models/", ".skin");
        return bodyStem is null || boardStem is null ? null : new Outfit(bodyStem, boardStem, deckArt, griptape, shape);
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

    private static QbValue Option(Thps3ProQb source, QbValue appearance, string slot, CancellationToken token)
    {
        var id = appearance.Require(slot).Require("desc_id").Key;
        QbValue? found = null;
        foreach (var row in source.RequireGlobal(slot).Elements())
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != QbTokenType.StartStruct || row.Field("desc_id") is not { } desc || desc.Key != id) continue;
            if (found != null) throw source.Bad($"Ambiguous option for '{slot}'.");
            found = row;
        }
        return found ?? throw source.Bad($"Unresolved appearance option for '{slot}'.");
    }

    internal static Motion? ReadMotion(Profile profile, Thps3ProQb shop, Thps3ProQb animations, Thps3ProQb skeletons,
        CancellationToken token)
    {
        // SkateshopAI randomly chooses several branches. Use the character's named standalone idle for a stable portrait.
        var clip = QbChecksum.HashLower("Idle_" + profile.Id);
        if (shop.Function(QbChecksum.HashLower("SkateshopAI")) is not { } ai ||
            !HasShopIdle(ai.Span, profile.Key, clip, token)) return null;

        var idle = RegisteredAnimation(animations, "animload_skateshop", clip, "anims/skateshop/", token);
        var bind = RegisteredAnimation(animations, "animload_human", QbChecksum.HashLower("default"), "anims/", token);
        if (idle is null || bind is null || skeletons.Function(QbChecksum.HashLower("skeletonload_all")) is not { } rigs)
            return null;
        string? skeleton = null;
        var commands = rigs.Span;
        for (var i = 0; i + 4 < commands.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (!Thps3ProQb.Named(commands[i], "LoadSkeleton") ||
                !Thps3ProQb.Assigns(commands, i + 1, "name", QbTokenType.String) ||
                !Thps3ProQb.Named(commands[i + 4], "human")) continue;
            if (skeleton != null || commands[i + 3].StringValue is not { } path ||
                ResourceStem(path, "skeletons/", ".ske") is null) return null;
            skeleton = path;
        }
        return skeleton is null ? null : new Motion(animations.ResolveName(clip), idle, bind, skeleton);
    }

    private static string? RegisteredAnimation(Thps3ProQb animations, string function, uint clip, string root,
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

    private static bool HasShopIdle(ReadOnlySpan<QbToken> tokens, uint actor, uint clip, CancellationToken token)
    {
        var nameSwitches = new Stack<bool>();
        var ownerDepth = 0;
        var ownerCases = 0;
        var found = false;
        var boardOn = false;
        for (var i = 0; i < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            switch (tokens[i].Type)
            {
                case QbTokenType.KeywordSwitch:
                    nameSwitches.Push(i + 2 < tokens.Length && tokens[i + 1].Type == QbTokenType.Arg &&
                                      Thps3ProQb.Named(tokens[i + 2], "name"));
                    break;
                case QbTokenType.KeywordEndSwitch:
                    if (nameSwitches.Count == ownerDepth) ownerDepth = 0;
                    if (!nameSwitches.TryPop(out _)) return false;
                    break;
                case QbTokenType.KeywordCase:
                case QbTokenType.KeywordDefault:
                    if (nameSwitches.Count == ownerDepth) ownerDepth = 0;
                    if (tokens[i].Type == QbTokenType.KeywordCase && nameSwitches.TryPeek(out var selectsName) &&
                        selectsName && i + 1 < tokens.Length && tokens[i + 1].Type == QbTokenType.Name &&
                        tokens[i + 1].NameChecksum == actor)
                    {
                        ownerDepth = nameSwitches.Count;
                        ownerCases++;
                    }
                    break;
                case QbTokenType.Name:
                    if (Thps3ProQb.Named(tokens[i], "SwitchOnBoard")) boardOn = true;
                    if (ownerDepth > 0 && nameSwitches.Count == ownerDepth && Thps3ProQb.Named(tokens[i], "PlayAnim") &&
                        PlaysClip(tokens[(i + 1)..], clip)) found = true;
                    break;
            }
        }
        return boardOn && found && ownerCases == 1 && nameSwitches.Count == 0;
    }

    private static bool PlaysClip(ReadOnlySpan<QbToken> arguments, uint clip)
    {
        static bool AssignsClip(ReadOnlySpan<QbToken> tokens, uint clip) => tokens.Length >= 3 &&
            Thps3ProQb.Assigns(tokens, 0, "Anim", QbTokenType.Name) && tokens[2].NameChecksum == clip;

        if (AssignsClip(arguments, clip)) return true;
        // Eddie's two permuted arguments both assign the same animation.
        return arguments.Length >= 8 && arguments[0] is { Type: QbTokenType.KeywordRandomPermute, RandomItemCount: 2 } &&
               AssignsClip(arguments[1..], clip) && arguments[4].Type == QbTokenType.Jump && AssignsClip(arguments[5..], clip);
    }

    private static string? ResourceStem(string path, string root, string suffix)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
               normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? normalized[..^suffix.Length] : null;
    }
}
