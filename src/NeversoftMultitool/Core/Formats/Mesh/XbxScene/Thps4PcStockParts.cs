// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;
using QbValue = NeversoftMultitool.Core.Formats.Mesh.RenderWare.Thps3ProQb.Value;
using Recipe = NeversoftMultitool.Core.Formats.Mesh.XbxScene.Thps4PcSkaterRecipe;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Applies the selected stock CAS options in master_editable_list order, including their literal texture swaps.</summary>
internal static class Thps4PcStockParts
{
    // The Windows GeomReplaceTexture command reads the unnumbered binding followed by replace1..replace6.
    private const int LastNumberedReplacement = 6;
    internal sealed record Dressed(IReadOnlyList<Recipe.MeshPart> Parts, IReadOnlyList<Recipe.PartArtwork> Artwork,
        QbValue Board);

    internal static Dressed? Read(Recipe.Profile profile, QbValue appearance, Func<string, Thps3ProQb> script,
        CancellationToken token)
    {
        var selected = new Dictionary<string, QbValue>(StringComparer.Ordinal);
        foreach (var (key, selection) in appearance.Fields())
        {
            token.ThrowIfCancellationRequested();
            var slot = key.Name.ToLowerInvariant();
            if (slot == "body_shape" && selection is { Kind: QbTokenType.Name })
            {
                continue;
            }

            if (selection is not { Kind: QbTokenType.StartStruct } value ||
                value.Fields().Any(f => f.Key.Key != QbChecksum.HashLower("desc_id")))
            {
                return null;
            }

            if (slot is "deck_graphic" or "griptape")
            {
                continue;
            }

            var source = slot switch
            {
                "body" or "board" or "skater_m_head" or "skater_m_torso" or "skater_m_legs" or "skater_m_socks"
                    => "cas_skater_m.qb",
                "skater_f_head" or "skater_f_torso" or "skater_f_legs" => "cas_skater_f.qb",
                "shoes" or "accessories" or "glasses" or "hat" or "left_bicep_tattoo" or "right_bicep_tattoo"
                    or "chest_tattoo" => "cas_skater_shared.qb",
                _ => null
            };
            if (source == null || !selected.TryAdd(slot, Recipe.Option(script(source), appearance, slot, token)))
            {
                return null;
            }
        }
        if (!selected.ContainsKey("body") || !selected.TryGetValue("board", out var board))
        {
            return null;
        }

        // Simple stock outfits have no conflicted or cross-target parts and need no additional script dependencies.
        string[] order = ["body", "skater_f_torso", "skater_f_legs", "shoes", "board"];
        if (selected.Keys.Except(order).Any())
        {
            order = script("cas_parts.qb").RequireGlobal("master_editable_list").Elements()
                .Select(row => row.Require("part").Name.ToLowerInvariant()).Where(selected.ContainsKey).ToArray();
            if (order.Length != selected.Count || order.Distinct().Count() != selected.Count)
            {
                return null;
            }
        }
        // create_model_from_appearance runs every disqualify_script before adding geometry or applying textures.
        foreach (var slot in order)
        {
            if (!selected.TryGetValue(slot, out var option))
            {
                continue;
            }

            foreach (var (name, commands) in option.InlineScripts())
            {
                if (name != QbChecksum.HashLower("disqualify_script") ||
                    !ApplyDisqualifier(commands.Span, selected, script))
                {
                    return null;
                }
            }
        }

        var meshes = new List<Recipe.MeshPart>();
        var artwork = new List<Recipe.PartArtwork>();
        foreach (var slot in order)
        {
            token.ThrowIfCancellationRequested();
            if (!selected.TryGetValue(slot, out var option))
            {
                continue;
            }

            if (!IsStockOption(option, profile.Key, selected, script) || !ReadArtwork(slot, option, selected, artwork))
            {
                return null;
            }

            if (option.Field("mesh") is { } mesh)
            {
                if (Recipe.ResourceStem(mesh.Text, "models/", ".skin") is not { } stem)
                {
                    return null;
                }

                meshes.Add(new Recipe.MeshPart(slot, stem));
            }
            else if (!slot.EndsWith("_tattoo", StringComparison.Ordinal) ||
                     option.Field("in")?.Key != QbChecksum.HashLower("body") || option.Field("replace") is null)
            {
                return null;
            }
        }
        if (meshes.Count < 2 || meshes[0].Slot != "body" || meshes[^1].Slot != "board")
        {
            return null;
        }

        return new Dressed(meshes.AsReadOnly(), artwork.AsReadOnly(), board);
    }

    private static bool IsStockOption(QbValue option, uint actor, Dictionary<string, QbValue> selected,
        Func<string, Thps3ProQb> script)
    {
        foreach (var (key, _) in option.Fields())
        {
            var name = key.Name.ToLowerInvariant();
            if (name is "desc_id" or "frontend_desc" or "mesh" or "only_with" or "only_if_unlocked" or
                "no_scaling_allowed" or "no_griptape" or "supports_kneepads" or "wheel_color_string" or "use_jets" or
                "hidden" or "no_color" or "not_with_backpack" or "is_long_sleeve" or "not_with_weird_hat" or
                "bighead_scale_info")
            {
                continue;
            }

            if (name == "flags" && option.Require("flags").Fields().All(f => f.Data is null &&
                (f.Key.Key == QbChecksum.HashLower("is_pro_head") || f.Key.Key == QbChecksum.HashLower("is_steamer_head") ||
                 f.Key.Key == QbChecksum.HashLower("is_caballero_head") &&
                 HasNoSelectedExclusions(f.Key.Key, selected, script("iniskater_exceptions.qb")))))
            {
                continue;
            }

            var stem = name.Length > 1 && name[^1] >= '1' && name[^1] <= '0' + LastNumberedReplacement ? name[..^1] : name;
            if (stem is not ("replace" or "with" or "in"))
            {
                return false;
            }
        }
        return (option.Field("only_with") is not { } owners || owners.Elements().Any(owner => owner.Key == actor)) &&
               (option.Field("only_if_unlocked") is not { } unlock || unlock.Key == actor);
    }

    private static bool HasNoSelectedExclusions(uint flag, Dictionary<string, QbValue> selected, Thps3ProQb script)
    {
        // Caballero's head excludes whole CAS slots. His stock appearance leaves all of those slots empty.
        var rules = script.RequireGlobal("cas_general_exceptions").Elements()
            .Where(row => row.Kind == QbTokenType.StartStruct && row.Field("condition") is { Kind: QbTokenType.StartStruct } condition &&
                          condition.Field("flag") is { Kind: QbTokenType.Name } test && test.Key == flag).ToArray();
        return rules is [var rule] && rule.Field("disqualify") is { Kind: QbTokenType.StartArray } excludes &&
               excludes.Elements().All(slot => slot.Kind == QbTokenType.StartStruct &&
                   slot.Fields().ToArray() is [{ Data: null } target] && !selected.ContainsKey(target.Key.Name.ToLowerInvariant()));
    }

    private static bool ReadArtwork(string slot, QbValue option, Dictionary<string, QbValue> selected,
        List<Recipe.PartArtwork> artwork)
    {
        for (var i = 0; i <= LastNumberedReplacement; i++)
        {
            var suffix = i == 0 ? string.Empty : i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var texture = option.Field("replace" + suffix);
            // GeomReplaceTexture looks up the image and destination only after it finds a source texture.
            // Vallely's stock head has an unused in=body argument alongside its own textured mesh.
            if (texture == null)
            {
                continue;
            }

            var destination = option.Field("in" + suffix);
            if (option.Field("with" + suffix) is not { } replacement ||
                !texture.Value.Text.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var owner = destination?.Name.ToLowerInvariant() ?? slot;
            var stem = replacement.Text.Replace('\\', '/');
            if (!selected.TryGetValue(owner, out var part) || part.Field("mesh") is null ||
                !stem.StartsWith("textures/", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            artwork.Add(new Recipe.PartArtwork(owner, texture.Value.Text, stem));
        }
        return true;
    }

    private static bool ApplyDisqualifier(ReadOnlySpan<QbToken> commands, Dictionary<string, QbValue> selected,
        Func<string, Thps3ProQb> script)
    {
        for (var i = 0; i < commands.Length;)
        {
            if (i + 6 < commands.Length && Thps3ProQb.Named(commands[i], "SetPart") &&
                Thps3ProQb.Assigns(commands, i + 1, "part", QbTokenType.Name) &&
                Thps3ProQb.Assigns(commands, i + 4, "desc_id", QbTokenType.Name))
            {
                // These stock head options assign the same body already selected by the original profile.
                if (!Thps3ProQb.Named(commands[i + 3], "body") ||
                    selected["body"].Require("desc_id").Key != commands[i + 6].NameChecksum)
                {
                    return false;
                }

                i += 7;
                continue;
            }
            if (commands[i].Type != QbTokenType.Name)
            {
                return false;
            }

            var call = commands[i++].NameChecksum;
            var helpers = script("iniskater_exceptions.qb");
            if (helpers.Function(call) is not { } function)
            {
                return false;
            }

            var body = function.Span;
            if (call == QbChecksum.HashLower("cas_temp_disq_remove_long_hair") && AllPartGuardsInactive(body, selected))
            {
                continue;
            }

            if (body.Length == 0 || body.Length % 4 != 0)
            {
                return false;
            }

            for (var j = 0; j < body.Length; j += 4)
            {
                if (!Thps3ProQb.Named(body[j], "ClearPart") || !Thps3ProQb.Assigns(body, j + 1, "part", QbTokenType.Name))
                {
                    return false;
                }

                var cleared = helpers.ResolveName(body[j + 3].NameChecksum).ToLowerInvariant();
                if (cleared is "body" or "board")
                {
                    return false;
                }

                selected.Remove(cleared);
            }
        }
        return true;
    }

    private static bool AllPartGuardsInactive(ReadOnlySpan<QbToken> commands, Dictionary<string, QbValue> selected)
    {
        // Hats conditionally change existing male and female hair. Stock pro heads include their hair.
        var depth = 0;
        for (var i = 0; i < commands.Length; i++)
        {
            if (depth == 0)
            {
                if (i + 4 >= commands.Length || commands[i].Type != QbTokenType.KeywordIf ||
                    !Thps3ProQb.Named(commands[i + 1], "GotPart") || !Thps3ProQb.Assigns(commands, i + 2, "part", QbTokenType.Name))
                {
                    return false;
                }

                var requiredPart = commands[i + 4].NameChecksum;
                if (selected.Keys.Any(slot => QbChecksum.HashLower(slot) == requiredPart))
                {
                    return false;
                }

                depth++;
                i += 4;
                continue;
            }
            if (commands[i].Type == QbTokenType.KeywordIf)
            {
                depth++;
            }

            if (commands[i].Type == QbTokenType.KeywordEndIf)
            {
                depth--;
            }

            if (commands[i].Type == QbTokenType.KeywordElse && depth == 1)
            {
                return false;
            }
        }
        return depth == 0;
    }
}
