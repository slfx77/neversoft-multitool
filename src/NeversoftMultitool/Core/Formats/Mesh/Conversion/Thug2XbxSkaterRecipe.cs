// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using Value = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>The literal parts and board artwork of a stock THUG2 appearance; arbitrary CAS programs are not executed.</summary>
internal sealed record Thug2XbxSkaterRecipe(
    IReadOnlyList<Thug2XbxSkaterRecipe.Part> Parts,
    Thug2XbxSkaterRecipe.Artwork? Deck,
    Thug2XbxSkaterRecipe.Artwork? Grip,
    Thug2XbxSkaterScale Scale)
{
    internal sealed record Part(string Slot, string Mesh);
    internal sealed record Artwork(string ReplaceTexture, string Image);

    private static readonly string[] SkaterScripts =
        ["scripts/game/cas_skater_m.qb", "scripts/game/cas_skater_f.qb", "scripts/game/cas_skater_shared.qb"];
    private static readonly string[] PedScripts = ["scripts/cas_ped_m.qb", "scripts/cas_ped_f.qb"];
    private static readonly string[] AppearanceScripts = [.. SkaterScripts, "scripts/profile_ped.qb"];
    private static readonly string[] AppearanceFields =
        ["body", "ped_body", "board", "deck_graphic", "griptape", "body_shape", "scale", "voice_prefix"];
    private static readonly string[] RemixPedSlots = ["ped_m_head", "ped_m_torso", "ped_m_legs"];
    private static readonly string[] RemixAppearanceFields = [.. AppearanceFields, .. RemixPedSlots, "board_bone_group"];
    private static readonly string[] PartFields = ["desc_id", "frontend_desc", "mesh", "hidden", "no_random", "multicolor"];
    private static readonly string[] GraphicFields = ["desc_id", "frontend_desc", "with", "is_a_deck"];
    private static readonly string[] ReplacementFields = ["replace", "in"];
    private static readonly string[] SelectionFields = ["desc_id"];

    internal static Thug2XbxSkaterRecipe Read(Func<string, byte[]?> read, Thug2XbxSkaterRoster.Profile profile,
        CancellationToken token) => Reader(read, remixPsp: false, token)(profile);

    internal static Func<Thug2XbxSkaterRoster.Profile, Thug2XbxSkaterRecipe> Reader(
        Func<string, byte[]?> read, bool remixPsp, CancellationToken token)
    {
        var scripts = new Dictionary<string, Thps3ProQb?>(StringComparer.Ordinal);
        Thps3ProQb? Script(string path)
        {
            token.ThrowIfCancellationRequested();
            if (!scripts.TryGetValue(path, out var script))
            {
                script = read(path) is { } bytes
                    ? new Thps3ProQb(Thug2XbxSkaterRoster.Parse(bytes, path, token), token) : null;
                scripts.Add(path, script);
            }
            return script;
        }

        return profile => ReadProfile(profile, read, Script, remixPsp, token);
    }

    private static Thug2XbxSkaterRecipe ReadProfile(Thug2XbxSkaterRoster.Profile profile, Func<string, byte[]?> read,
        Func<string, Thps3ProQb?> script, bool remixPsp, CancellationToken token)
    {
        var profiles = script("scripts/game/skater/skater_profile.qb")
            ?? throw new InvalidDataException("The selected THUG2 profile script is unavailable.");
        Value? matched = null;
        foreach (var row in profiles.RequireGlobal("master_skater_list").Elements())
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != QbTokenType.StartStruct || row.Field("name") is not { Kind: QbTokenType.Name } name
                || name.Key != profile.Key)
            {
                continue;
            }
            if (matched.HasValue)
            {
                throw profiles.Bad("The selected profile is ambiguous.");
            }
            matched = row;
        }
        if (matched is not { } current || current.Field("default_appearance") is not { Kind: QbTokenType.Name } selected
            || selected.Key != profile.Appearance.Key || current.Field("stance") is not { Kind: QbTokenType.Name } stance
            || stance.Key != profile.Stance.Key)
        {
            throw profiles.Bad("The selected profile appearance changed or is ambiguous.");
        }

        Value? declaration = null;
        foreach (var path in AppearanceScripts)
        {
            if (script(path)?.Global(profile.Appearance.Key) is not { } candidate)
            {
                continue;
            }
            if (declaration.HasValue || candidate.Kind != QbTokenType.StartStruct)
            {
                throw candidate.Source.Bad("The selected appearance is ambiguous or not a literal structure.");
            }
            declaration = candidate;
        }
        var appearance = declaration ?? throw profiles.Bad("The selected default appearance is unavailable.");
        RequireFields(appearance, remixPsp ? RemixAppearanceFields : AppearanceFields, token);
        var body = appearance.Field("body");
        var pedBody = appearance.Field("ped_body");
        if (appearance.Field("board") is not { } board)
        {
            throw appearance.Source.Bad("A stock actor requires a board selection.");
        }
        var selectedParts = new Dictionary<uint, Part>();
        AddPart("board", board);
        var hasPedParts = remixPsp && RemixPedSlots.Any(slot => appearance.Field(slot).HasValue);
        if (hasPedParts)
        {
            if (body.HasValue || pedBody.HasValue)
            {
                throw appearance.Source.Bad("A Remix pedestrian cannot mix a whole body with separate parts.");
            }
            foreach (var slot in RemixPedSlots)
            {
                AddPart(slot, appearance.Require(slot));
            }
        }
        else if (body.HasValue != pedBody.HasValue)
        {
            AddPart(body.HasValue ? "body" : "ped_body", body ?? pedBody!.Value);
        }
        else
        {
            throw appearance.Source.Bad("A stock actor requires exactly one body selection.");
        }
        var order = script("scripts/game/cas_parts.qb")?.RequireGlobal("master_editable_list")
            ?? throw profiles.Bad("The appearance part order is unavailable.");
        var parts = new List<Part>(selectedParts.Count);
        foreach (var row in order.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (row.Kind != QbTokenType.StartStruct || row.Field("part") is not { Kind: QbTokenType.Name } part)
            {
                continue;
            }
            if (selectedParts.TryGetValue(part.Key, out var selectedPart))
            {
                parts.Add(selectedPart);
            }
        }
        if (parts.Count != selectedParts.Count || parts.Distinct().Count() != selectedParts.Count)
        {
            throw order.Source.Bad("The selected part order is incomplete or ambiguous.");
        }

        var decks = appearance.Field("deck_graphic").HasValue || appearance.Field("griptape").HasValue
            ? script("scripts/game/decks.qb") : null;
        return new Thug2XbxSkaterRecipe(parts.AsReadOnly(),
            ReadArtwork(appearance, "deck_graphic", decks, token), ReadArtwork(appearance, "griptape", decks, token),
            Thug2XbxSkaterScale.Read(read, appearance, token));

        void AddPart(string slot, Value selection) =>
            selectedParts.Add(QbChecksum.HashLower(slot), ReadPart(slot, selection, script, token));
    }

    private static Part ReadPart(string slot, Value selection, Func<string, Thps3ProQb?> read, CancellationToken token)
    {
        var id = SelectionId(selection, token);
        Value? option = null;
        foreach (var path in slot == "ped_body" || RemixPedSlots.Contains(slot) ? PedScripts : SkaterScripts)
        {
            if (read(path) is not { } source)
            {
                continue;
            }
            if (FindOption(source, slot, id, token) is not { } candidate)
            {
                continue;
            }
            if (option.HasValue)
            {
                throw source.Bad($"Ambiguous '{slot}' option.");
            }
            option = candidate;
        }
        var value = option ?? throw selection.Source.Bad($"The '{slot}' option is unavailable.");
        RequireFields(value, PartFields, token);
        if (value.Require("mesh") is not { Kind: QbTokenType.String } mesh)
        {
            throw value.Source.Bad("The selected mesh is not a literal path.");
        }
        return new Part(slot, mesh.Text);
    }

    private static Artwork? ReadArtwork(Value appearance, string slot, Thps3ProQb? decks, CancellationToken token)
    {
        if (appearance.Field(slot) is not { } selection)
        {
            return null;
        }
        var option = decks is null ? null : FindOption(decks, slot, SelectionId(selection, token), token);
        var value = option ?? throw appearance.Source.Bad($"The selected '{slot}' option is unavailable.");
        var common = "common_" + slot + "_params";
        RequireFields(value, [.. GraphicFields, common], token);
        // Generic grip can carry the menu's self-named deck category alongside the texture replacement.
        if (value.Field("is_a_deck") is { } category &&
            (category.Kind != QbTokenType.Name || category.Key != QbChecksum.HashLower("is_a_deck")))
        {
            throw value.Source.Bad("The selected artwork has an unknown deck category.");
        }
        if (!value.Flag(common) || decks!.RequireGlobal(common) is not { Kind: QbTokenType.StartStruct } parameters)
        {
            throw value.Source.Bad("The artwork does not use the declared board replacement parameters.");
        }
        RequireFields(parameters, ReplacementFields, token);
        if (parameters.Require("in") is not { Kind: QbTokenType.Name } target || target.Key != QbChecksum.HashLower("board")
            || parameters.Require("replace") is not { Kind: QbTokenType.String } replace
            || value.Require("with") is not { Kind: QbTokenType.String } image)
        {
            throw value.Source.Bad("The selected artwork is not a literal board texture replacement.");
        }
        return new Artwork(replace.Text, image.Text);
    }

    private static uint SelectionId(Value selection, CancellationToken token)
    {
        RequireFields(selection, SelectionFields, token);
        return selection.Require("desc_id").Key;
    }

    private static Value? FindOption(Thps3ProQb source, string slot, uint id, CancellationToken token)
    {
        if (source.Global(QbChecksum.HashLower(slot)) is not { Kind: QbTokenType.StartArray } options)
        {
            return null;
        }
        Value? selected = null;
        foreach (var option in options.Elements())
        {
            token.ThrowIfCancellationRequested();
            if (option.Kind != QbTokenType.StartStruct || option.Field("desc_id") is not { Kind: QbTokenType.Name } key
                || key.Key != id)
            {
                continue;
            }
            if (selected.HasValue)
            {
                throw source.Bad($"Ambiguous '{slot}' option.");
            }
            selected = option;
        }
        return selected;
    }

    private static void RequireFields(Value value, IReadOnlyList<string> allowed, CancellationToken token)
    {
        var seen = new HashSet<uint>();
        foreach (var field in value.Fields())
        {
            token.ThrowIfCancellationRequested();
            if (!seen.Add(field.Key.Key) || !allowed.Any(name => QbChecksum.HashLower(name) == field.Key.Key))
            {
                throw value.Source.Bad($"Unsupported or repeated appearance field '{field.Key.Name}'.");
            }
        }
        if (value.InlineScripts().Any())
        {
            throw value.Source.Bad("The selected appearance contains an executable callback.");
        }
    }
}
