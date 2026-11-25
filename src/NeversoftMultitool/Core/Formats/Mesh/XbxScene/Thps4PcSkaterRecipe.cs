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
    internal sealed record Outfit(string BodyStem, string BoardStem, string ReplaceTexture, string DeckImageStem);
    internal sealed record Motion(string IdleName, string IdleStem, string DefaultStem, string Skeleton);

    internal static Profile? FindProfile(QbFile script, CancellationToken token)
    {
        var source = new Thps3ProQb(script, token);
        Profile? result = null;
        foreach (var row in source.RequireGlobal("master_skater_list").Elements())
        {
            token.ThrowIfCancellationRequested();
            var name = row.Require("name");
            // The other retail profiles require additional clothing, scaling, or CAS polygon removal.
            if (name.Key != QbChecksum.HashLower("jango")) continue;
            if (result != null || !row.Flag("is_secret")) return null;
            result = new Profile(name.Key, name.Name.ToLowerInvariant(), row.Require("display_name").Text,
                row.Require("default_appearance").Key);
        }
        return result;
    }

    internal static Outfit? ReadOutfit(Profile profile, QbFile partsFile, QbFile decksFile, CancellationToken token)
    {
        var parts = new Thps3ProQb(partsFile, token);
        var decks = new Thps3ProQb(decksFile, token);
        if (parts.Global(profile.Appearance) is not { } appearance) return null;
        // Every authored appearance slot must be present in the assembled actor.
        foreach (var (slot, selection) in appearance.Fields())
        {
            if (slot.Key != QbChecksum.HashLower("body") && slot.Key != QbChecksum.HashLower("board") &&
                slot.Key != QbChecksum.HashLower("deck_graphic")) return null;
            if (selection is not { Kind: QbTokenType.StartStruct } value ||
                value.Fields().Any(field => field.Key.Key != QbChecksum.HashLower("desc_id"))) return null;
        }

        var body = Option(parts, appearance, "body", token);
        var board = Option(parts, appearance, "board", token);
        var deck = Option(decks, appearance, "deck_graphic", token);
        if (!body.Flag("no_scaling_allowed") || !board.Flag("no_griptape") ||
            !deck.Flag("common_deck_graphic_params") || deck.Require("skater").Key != profile.Key) return null;

        var replacement = decks.RequireGlobal("common_deck_graphic_params");
        if (replacement.Require("in").Key != QbChecksum.HashLower("board")) return null;
        var image = deck.Require("with").Text.Replace('\\', '/');
        var bodyStem = ResourceStem(body.Require("mesh").Text, "models/", ".skin");
        var boardStem = ResourceStem(board.Require("mesh").Text, "models/", ".skin");
        if (bodyStem is null || boardStem is null || !image.StartsWith("textures/boards/", StringComparison.OrdinalIgnoreCase))
            return null;
        return new Outfit(bodyStem, boardStem, replacement.Require("replace").Text, image);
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

    internal static Motion? ReadMotion(Profile profile, QbFile shopFile, QbFile animFile, QbFile rigFile,
        CancellationToken token)
    {
        // SkateshopAI randomly chooses several branches. Use the character's named standalone idle for a stable portrait.
        var clip = QbChecksum.HashLower("Idle_Jango");
        var shop = new Thps3ProQb(shopFile, token);
        if (shop.Function(QbChecksum.HashLower("SkateshopAI")) is not { } ai ||
            !HasShopIdle(ai.Span, profile.Key, clip, token)) return null;

        var animations = new Thps3ProQb(animFile, token);
        var idle = RegisteredAnimation(animations, "animload_skateshop", clip, "anims/skateshop/", token);
        var bind = RegisteredAnimation(animations, "animload_human", QbChecksum.HashLower("default"), "anims/", token);
        var skeletons = new Thps3ProQb(rigFile, token);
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
        return skeleton is null ? null : new Motion(animFile.ResolveName(clip), idle, bind, skeleton);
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
                    if (ownerDepth > 0 && nameSwitches.Count == ownerDepth && i + 3 < tokens.Length &&
                        Thps3ProQb.Named(tokens[i], "PlayAnim") &&
                        Thps3ProQb.Assigns(tokens, i + 1, "Anim", QbTokenType.Name) &&
                        tokens[i + 3].NameChecksum == clip) found = true;
                    break;
            }
        }
        return boardOn && found && ownerCases == 1 && nameSwitches.Count == 0;
    }

    private static string? ResourceStem(string path, string root, string suffix)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.StartsWith(root, StringComparison.OrdinalIgnoreCase) &&
               normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
            ? normalized[..^suffix.Length] : null;
    }
}
