// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>Chooses a playable clip from the character's normal SkateshopAI motion switch.</summary>
internal static class Thps4PcShopIdle
{
    internal readonly record struct Choice(uint Key, bool Flipped, uint? PropSetup = null);

    internal static Choice? Select(ReadOnlyMemory<QbToken> script, Thps4PcSkaterRecipe.Profile profile,
        out IReadOnlyList<Choice> bodyClips, CancellationToken token)
    {
        bodyClips = [];
        var tokens = script.Span;
        var board = false;
        var useDefault = false;
        uint? propSetup = null;
        ReadOnlyMemory<QbToken>? selected = null;
        for (var i = 0; i + 2 < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (Thps3ProQb.Named(tokens[i], "SwitchOnBoard"))
            {
                board = true;
            }

            if (Thps3ProQb.Named(tokens[i], "SwitchOffBoard"))
            {
                return null;
            }

            if (tokens[i].Type != QbTokenType.KeywordSwitch || tokens[i + 1].Type != QbTokenType.Arg ||
                !Thps3ProQb.Named(tokens[i + 2], "name"))
            {
                continue;
            }

            var cases = Cases(script[(i + 3)..], token);
            if (cases is null)
            {
                return null;
            }

            var hasActor = cases.TryGetValue(profile.Key, out var arm);
            if (hasActor && HasSeparateProp(arm.Span))
            {
                var guard = arm.Span;
                if (propSetup.HasValue || guard.Length != 5 || guard[0].Type != QbTokenType.KeywordIf ||
                    guard[1].Type != QbTokenType.KeywordNot || !Thps3ProQb.Named(guard[2], "SpecialItemExists") ||
                    guard[3].Type != QbTokenType.Name || guard[4].Type != QbTokenType.KeywordEndIf)
                {
                    return null;
                }

                propSetup = guard[3].NameChecksum;
            }
            // Other name switches set up props or remap identities for the custom-skater screen.
            if (!cases.ContainsKey(QbChecksum.HashLower("editskater_male")) ||
                !cases.ContainsKey(QbChecksum.HashLower("editskater_female")))
            {
                continue;
            }

            if (selected.HasValue || !hasActor && (profile.IsSecret || !cases.TryGetValue(0, out arm)))
            {
                return null;
            }

            selected = arm;
            useDefault = !hasActor;
        }
        if (!board || selected is not { } branch)
        {
            return null;
        }

        if (!propSetup.HasValue)
        {
            var choice = SelectClip(branch.Span, profile, useDefault, token);
            if (choice.HasValue && !useDefault)
            {
                bodyClips = Thps4PcShopClips.Read(branch.Span, profile.Flipped, token);
            }
            return choice;
        }

        return !useDefault && Thps4PcShopPropRecipe.SelectPermutedIdle(branch.Span) is { } key
            ? new Choice(key, profile.Flipped, propSetup) : null;
    }

    private static Dictionary<uint, ReadOnlyMemory<QbToken>>? Cases(ReadOnlyMemory<QbToken> body, CancellationToken token)
    {
        var tokens = body.Span;
        var cases = new Dictionary<uint, ReadOnlyMemory<QbToken>>();
        var depth = 0;
        uint? current = null;
        var start = 0;
        for (var i = 0; i < tokens.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var kind = tokens[i].Type;
            if (kind == QbTokenType.KeywordSwitch)
            {
                depth++;
                continue;
            }
            if (kind == QbTokenType.KeywordEndSwitch && depth > 0)
            {
                depth--;
                continue;
            }
            if (depth != 0 || kind is not (QbTokenType.KeywordCase or QbTokenType.KeywordDefault or QbTokenType.KeywordEndSwitch))
            {
                continue;
            }

            if (current.HasValue && !cases.TryAdd(current.Value, body[start..i]))
            {
                return null;
            }

            if (kind == QbTokenType.KeywordEndSwitch)
            {
                return cases;
            }

            current = 0;
            if (kind == QbTokenType.KeywordCase)
            {
                if (++i >= tokens.Length || tokens[i].Type != QbTokenType.Name)
                {
                    return null;
                }

                current = tokens[i].NameChecksum;
            }
            start = i + 1;
        }
        return null;
    }

    private static bool HasSeparateProp(ReadOnlySpan<QbToken> arm)
    {
        foreach (var command in arm)
        {
            if (Thps3ProQb.Named(command, "SpecialItemExists") || Thps3ProQb.Named(command, "TurnOnSSGuitar") ||
                Thps3ProQb.Named(command, "TurnOnSpecialItem"))
            {
                return true;
            }
        }

        return false;
    }

    private static Choice? SelectClip(ReadOnlySpan<QbToken> arm, Thps4PcSkaterRecipe.Profile profile, bool useDefault,
        CancellationToken token)
    {
        var eponymous = QbChecksum.HashLower("Idle_" + profile.Id);
        var pose = QbChecksum.HashLower("Idle_" + profile.Id + "Pose1");
        var choices = new Dictionary<Choice, int>();
        var starts = new HashSet<long>();
        var hasRandom = false;
        var flipped = profile.Flipped;
        Choice? eponymousInSequence = null;
        for (var i = 0; i < arm.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            if (starts.Contains(arm[i].Offset))
            {
                flipped = profile.Flipped;
            }

            if (Thps3ProQb.Named(arm[i], "flip"))
            {
                flipped = !flipped;
            }

            if (arm[i] is { Type: QbTokenType.KeywordRandom, RandomItems: { } items } random)
            {
                // In THPS4 each unweighted random offset is relative to the end of its own int32.
                hasRandom = true;
                starts.Clear();
                for (var j = 0; j < items.Length; j++)
                {
                    starts.Add(random.Offset + 5 + 4 * (j + 1) + items[j].JumpOffset);
                }

                continue;
            }
            if (!Thps3ProQb.Named(arm[i], "PlayAnim") || i + 3 >= arm.Length)
            {
                continue;
            }

            var args = arm[(i + 1)..];
            if (!Thps3ProQb.Assigns(args, 0, "Anim", QbTokenType.Name))
            {
                // Eddie's PlayAnim permutes two identical assignments at the argument level.
                if (args.Length >= 8 && args[0] is { Type: QbTokenType.KeywordRandomPermute, RandomItemCount: 2 } &&
                    Thps3ProQb.Assigns(args, 1, "Anim", QbTokenType.Name) && args[3].NameChecksum == eponymous &&
                    args[4].Type == QbTokenType.Jump && Thps3ProQb.Assigns(args, 5, "Anim", QbTokenType.Name) &&
                    args[7].NameChecksum == eponymous)
                {
                    return new Choice(eponymous, flipped);
                }

                continue;
            }
            var clip = args[2].NameChecksum;
            var choice = new Choice(clip, flipped);
            if (clip == eponymous)
            {
                eponymousInSequence ??= choice;
            }
            // A whole one-command alternative can stand alone in a portrait, including the switch's default arm.
            if (hasRandom && !starts.Contains(arm[i].Offset) || args.Length > 3 &&
                args[3].Type != QbTokenType.Jump && !Thps3ProQb.Named(args[3], "stream_freq"))
            {
                continue;
            }

            if (useDefault || clip == pose || clip == eponymous)
            {
                return choice;
            }

            choices[choice] = choices.GetValueOrDefault(choice) + 1;
        }
        // When there are several complete branches, prefer the most frequently authored character motion.
        // StandIdleA/B/C are shared shop alternatives; preserve source order when the counts tie.
        return eponymousInSequence ?? choices.OrderBy(pair => pair.Key.Key == QbChecksum.HashLower("StandIdleA") ||
                pair.Key.Key == QbChecksum.HashLower("StandIdleB") || pair.Key.Key == QbChecksum.HashLower("StandIdleC"))
            .ThenByDescending(pair => pair.Value).Select(pair => (Choice?)pair.Key).FirstOrDefault();
    }
}
