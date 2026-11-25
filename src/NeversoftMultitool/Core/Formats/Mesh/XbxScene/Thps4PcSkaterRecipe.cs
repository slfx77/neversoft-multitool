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
    internal sealed record MeshPart(string Slot, string Stem);
    internal sealed record Outfit(IReadOnlyList<MeshPart> Parts, Artwork? Deck, Artwork? Griptape, uint? BodyShape);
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
            if (!seen.Add(name.Key)) ambiguous.Add(name.Key);
            if (row.Flag("is_secret") && row.Field("default_appearance") is { Kind: QbTokenType.Name } appearance &&
                row.Field("display_name") is { Kind: QbTokenType.String or QbTokenType.LocalString } display)
                profiles.Add(new Profile(name.Key, name.Name.ToLowerInvariant(), display.Text, appearance.Key));
        }
        return profiles.Where(profile => !ambiguous.Contains(profile.Key)).ToArray();
    }

    internal static Outfit? ReadOutfit(Profile profile, Func<string, Thps3ProQb> readScript, CancellationToken token)
    {
        var parts = readScript("cas_skater_m.qb");
        if (parts.Global(profile.Appearance) is not { } appearance) return null;
        // A complete appearance can use these mesh slots, unmodified images and the stock body shape.
        // Other profiles require features such as procedural dressing, color adjustments or tattoos.
        foreach (var (slot, selection) in appearance.Fields())
        {
            if (slot.Key == QbChecksum.HashLower("body_shape") && selection is { Kind: QbTokenType.Name }) continue;
            if (slot.Name.ToLowerInvariant() is not ("body" or "board" or "deck_graphic" or "griptape" or
                "skater_f_torso" or "skater_f_legs" or "shoes")) return null;
            if (selection is not { Kind: QbTokenType.StartStruct } value ||
                value.Fields().Any(field => field.Key.Key != QbChecksum.HashLower("desc_id"))) return null;
        }

        var selected = new List<MeshPart>();
        var body = Option(parts, appearance, "body", token);
        var board = Option(parts, appearance, "board", token);
        if (!AddMesh("body", body)) return null;
        foreach (var slot in new[] { "skater_f_torso", "skater_f_legs", "shoes" })
        {
            if (appearance.Field(slot) is null) continue;
            var source = readScript(slot == "shoes" ? "cas_skater_shared.qb" : "cas_skater_f.qb");
            var option = Option(source, appearance, slot, token);
            if (!AddMesh(slot, option)) return null;
        }
        if (!AddMesh("board", board)) return null;

        Artwork? deckArt = null;
        if (appearance.Field("deck_graphic").HasValue)
        {
            var decks = readScript("decks.qb");
            var deck = Option(decks, appearance, "deck_graphic", token);
            if (deck.Require("skater").Key != profile.Key ||
                (deckArt = ReadArtwork(decks, deck, "common_deck_graphic_params")) == null) return null;
        }
        var hasGrip = appearance.Field("griptape").HasValue;
        if (hasGrip && board.Flag("no_griptape")) return null;
        Artwork? griptape = null;
        if (hasGrip)
        {
            var decks = readScript("decks.qb");
            griptape = ReadArtwork(decks, Option(decks, appearance, "griptape", token), "common_griptape_params");
            if (griptape is null) return null;
        }
        return new Outfit(selected.AsReadOnly(), deckArt, griptape, appearance.Field("body_shape")?.Key);

        bool AddMesh(string slot, QbValue option)
        {
            foreach (var (key, _) in option.Fields())
            {
                if (key.Name.ToLowerInvariant() is not ("desc_id" or "frontend_desc" or "mesh" or "only_with" or
                    "no_scaling_allowed" or "no_griptape" or "supports_kneepads" or "wheel_color_string" or "use_jets"))
                    return false;
            }
            if (option.Field("only_with") is { } owners && !owners.Elements().Any(owner => owner.Key == profile.Key))
                return false;
            var stem = ResourceStem(option.Require("mesh").Text, "models/", ".skin");
            if (stem == null) return false;
            selected.Add(new MeshPart(slot, stem));
            return true;
        }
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
        CancellationToken token, bool requiresShopShoes = false)
    {
        if (shop.Function(QbChecksum.HashLower("SkateshopAI")) is not { } ai ||
            requiresShopShoes && !ShopEnablesShoes(ai.Span, profile.Key, token)) return null;
        var clip = QbChecksum.HashLower("Idle_" + profile.Id);
        if (!HasShopIdle(ai.Span, profile.Key, clip, false, token))
        {
            // Daisy has no eponymous idle. Pose1 is a complete, equally weighted random choice in her own case.
            clip = QbChecksum.HashLower("Idle_" + profile.Id + "Pose1");
            if (!HasShopIdle(ai.Span, profile.Key, clip, true, token)) return null;
        }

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

    private static bool HasShopIdle(ReadOnlySpan<QbToken> tokens, uint actor, uint clip, bool standalone,
        CancellationToken token)
    {
        var nameSwitches = new Stack<int>();
        var actorSwitches = new HashSet<int>();
        var ownerDepth = 0;
        QbToken? random = null;
        var found = false;
        var boardOn = false;
        for (var i = 0; i < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            switch (tokens[i].Type)
            {
                case QbTokenType.KeywordSwitch:
                    nameSwitches.Push(i + 2 < tokens.Length && tokens[i + 1].Type == QbTokenType.Arg &&
                                      Thps3ProQb.Named(tokens[i + 2], "name") ? i : -1);
                    break;
                case QbTokenType.KeywordEndSwitch:
                    if (nameSwitches.Count == ownerDepth) ownerDepth = 0;
                    if (!nameSwitches.TryPop(out _)) return false;
                    break;
                case QbTokenType.KeywordCase:
                case QbTokenType.KeywordDefault:
                    if (nameSwitches.Count == ownerDepth) ownerDepth = 0;
                    if (tokens[i].Type == QbTokenType.KeywordCase && nameSwitches.TryPeek(out var nameSwitch) &&
                        nameSwitch >= 0 && i + 1 < tokens.Length && tokens[i + 1].Type == QbTokenType.Name &&
                        tokens[i + 1].NameChecksum == actor)
                    {
                        if (!actorSwitches.Add(nameSwitch)) return false;
                        ownerDepth = nameSwitches.Count;
                        random = null;
                    }
                    break;
                case QbTokenType.KeywordRandom:
                    if (ownerDepth > 0 && nameSwitches.Count == ownerDepth) random = tokens[i];
                    break;
                case QbTokenType.Name:
                    if (nameSwitches.Count == 0 && Thps3ProQb.Named(tokens[i], "SwitchOnBoard")) boardOn = true;
                    if (Thps3ProQb.Named(tokens[i], "SwitchOffBoard")) return false;
                    if (ownerDepth > 0 && nameSwitches.Count == ownerDepth && Thps3ProQb.Named(tokens[i], "PlayAnim") &&
                        PlaysClip(tokens[(i + 1)..], clip) &&
                        (!standalone || IsStandaloneChoice(tokens[i..], random))) found = true;
                    break;
            }
        }
        return boardOn && found && nameSwitches.Count == 0;
    }

    private static bool IsStandaloneChoice(ReadOnlySpan<QbToken> command, QbToken? random)
    {
        if (command.Length < 5 || command[4].Type != QbTokenType.Jump || random?.RandomItems is not { } choices)
            return false;
        // THPS4 Random stores unweighted relative jumps. Each offset is relative to the end of its own int32.
        for (var i = 0; i < choices.Length; i++)
            if (random.Offset + 5 + 4 * (i + 1) + choices[i].JumpOffset == command[0].Offset)
                return true;
        return false;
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
