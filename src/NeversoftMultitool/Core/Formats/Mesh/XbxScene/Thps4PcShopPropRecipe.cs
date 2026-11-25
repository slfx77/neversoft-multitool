// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>A separately animated shop item locked to the actor entity's origin.</summary>
internal sealed record Thps4PcShopPropRecipe(string Name, string SkinPath, string TexturePath, string CasPath,
    string SkeletonPath, string DefaultPosePath, string IdlePath, string IdleName, bool Flipped)
{
    // The ordinary shop actor is valid on its own when its setup arm has no item.
    // A selected but unresolved item invalidates that actor at the catalog's existing source-error boundary.
    internal static Thps4PcShopPropRecipe? Read(Thps4PcSkaterRecipe.Motion motion, Func<string, Thps3ProQb> readScript,
        Func<string, string> requireFile, CancellationToken token, string platformExtension = ".dat")
    {
        if (motion.PropSetup is not { } setup)
        {
            return null;
        }

        token.ThrowIfCancellationRequested();
        var shop = readScript("skateshop.qb");
        var items = readScript("specialitems.qb");
        var factory = shop.Function(setup) ?? throw shop.Bad("Missing shop item setup.");
        var create = factory.Span;
        if (create.Length != 5 || !Named(create[0], "DestroyAllSpecialItems") || !Named(create[1], "TurnOnSpecialItem") ||
            !Thps3ProQb.Assigns(create, 2, "specialitem_details", QbTokenType.Name))
        {
            throw shop.Bad("Unsupported shop item setup.");
        }

        var spawn = items.Function(QbChecksum.HashLower("TurnOnSpecialItem")) ?? throw items.Bad("Missing special item creation.");
        // The native CreateSpecialItem default is the skater entity's root, with zero offset. A bone or offset
        // argument would require a different attachment and is excluded by this exact command shape.
        if (!Matches(spawn.Span, "CreateSpecialItem", "index", QbTokenType.Equals, 0, "params", QbTokenType.Equals,
                QbTokenType.Arg, "specialitem_details"))
        {
            throw items.Bad("Unsupported shop item attachment.");
        }

        var definition = items.Global(create[4].NameChecksum) ?? throw items.Bad("Missing shop item definition.");
        if (definition.Require("Position").Vector != Vector3.Zero || definition.Require("Angles").Vector != Vector3.Zero ||
            definition.Require("Class").Key != QbChecksum.HashLower("GameObject") ||
            definition.Require("Type").Key != QbChecksum.HashLower("SpecialItem"))
        {
            throw items.Bad("Unsupported shop item transform or object class.");
        }

        var skin = Thps4PcSkaterRecipe.ResourceStem(definition.Require("model").Text, "specialitems/", ".skin") ??
                   throw items.Bad("Invalid shop item skin.");
        var trigger = items.Function(definition.Require("TriggerScript").Key) ?? throw items.Bad("Missing shop item trigger.");
        var commands = trigger.Span;
        if (commands.Length != 11 || !Named(commands[0], "SpecialItem_SyncAnims") ||
            !Thps3ProQb.Assigns(commands, 1, "Anim1", QbTokenType.Name) ||
            !Thps3ProQb.Assigns(commands, 4, "Cycle", QbTokenType.Name) || !Named(commands[6], "Cycle") ||
            !Thps3ProQb.Assigns(commands, 7, "Anim2", QbTokenType.Name) || !Named(commands[10], "DoNotTurnOff"))
        {
            throw items.Bad("Unsupported shop item animation trigger.");
        }

        var selected = QbChecksum.HashLower(motion.IdleName);
        var anim1 = commands[3].NameChecksum;
        var anim2 = commands[9].NameChecksum;
        if (anim1 == anim2 || selected != anim1 && selected != anim2)
        {
            throw items.Bad("Shop item does not follow the selected idle.");
        }

        var sync = items.Function(commands[0].NameChecksum) ?? throw items.Bad("Missing shop item synchronization.");
        var flipped = FollowSelectedClip(sync.Span, selected == anim1, motion.Flipped, items, token);

        var animations = readScript("allanims.qb");
        var registry = definition.Require("animName").Name;
        var registryBody = animations.Function(QbChecksum.HashLower(registry)) ?? throw animations.Bad("Missing item animation loader.");
        if (registryBody.Length < 2 || !Named(registryBody.Span[0], "SetReferenceChecksum") || !Named(registryBody.Span[1], registry))
        {
            throw animations.Bad("Shop item animation loader has a different reference skeleton.");
        }

        var rest = Thps4PcSkaterRecipe.RegisteredAnimation(animations, registry, QbChecksum.HashLower("default"), "anims/", token);
        var idle = Thps4PcSkaterRecipe.RegisteredAnimation(animations, registry, selected, "anims/", token);
        var skeletons = readScript("skeleton.qb");
        var skeleton = Thps4PcSkaterRecipe.RegisteredSkeleton(skeletons, definition.Require("skeletonName").Key, token);
        if (rest == null || idle == null || skeleton == null)
        {
            throw items.Bad("Unresolved shop item rig or registered animations.");
        }

        var source = "models/" + skin;
        // The Windows compiler joins the type to the stem (Guitarskin.dat); PS2 retains Guitar.skin.ps2.
        string Asset(string stem, string type) => requireFile(platformExtension == ".ps2"
            ? $"{stem}.{type}.ps2" : $"{stem}{type}{platformExtension}");
        return new Thps4PcShopPropRecipe(definition.Require("Name").Name,
            Asset(source, "skin"), Asset(source, "tex"), Asset(source, "cas"), requireFile(skeleton),
            Asset(rest, "ska"), Asset(idle, "ska"), motion.IdleName, flipped);
    }

    // A single PlayAnim permutes literal animation arguments. Use the most frequent complete alternative.
    internal static uint? SelectPermutedIdle(ReadOnlySpan<QbToken> arm)
    {
        if (arm.Length < 13 || !Named(arm[0], "PlayAnim") ||
            arm[1] is not { Type: QbTokenType.KeywordRandomPermute, RandomItems: { } items } ||
            items.Length != (arm.Length - 5) / 4 || (arm.Length - 5) % 4 != 0 ||
            !Thps3ProQb.Assigns(arm, arm.Length - 4, "stream_freq", QbTokenType.KeywordRandomRange) ||
            arm[^1].Type != QbTokenType.Pair)
        {
            return null;
        }

        var choices = new Dictionary<uint, int>();
        long? end = null;
        for (var j = 0; j < items.Length; j++)
        {
            var start = 2 + 4 * j;
            if (items[j].Weight != 1 || arm[start].Offset != arm[1].Offset + 5 + 4 * (j + 1) + items[j].JumpOffset ||
                !Thps3ProQb.Assigns(arm, start, "Anim", QbTokenType.Name))
            {
                return null;
            }

            var key = arm[start + 2].NameChecksum;
            choices[key] = choices.GetValueOrDefault(key) + 1;
            if (j == items.Length - 1)
            {
                break;
            }

            var jump = arm[start + 3];
            var destination = jump.Offset + 5 + jump.JumpOffset;
            if (jump.Type != QbTokenType.Jump || end.HasValue && end != destination)
            {
                return null;
            }

            end = destination;
        }
        if (end is not { } after || after < arm[^5].Offset + 5 || after > arm[^4].Offset)
        {
            return null;
        }

        var mostFrequent = choices.OrderByDescending(pair => pair.Value).ToArray();
        return mostFrequent.Length == 1 || mostFrequent[0].Value > mostFrequent[1].Value ? mostFrequent[0].Key : null;
    }

    // Follow only the branch reached by this trigger and parent clip. Inactive effects (particles, wobble,
    // optional board hiding) have no bearing on the guitar. Unsupported active commands decline admission.
    private static bool FollowSelectedClip(ReadOnlySpan<QbToken> tokens, bool first, bool parentFlipped,
        Thps3ProQb source, CancellationToken token)
    {
        if (tokens.Length < 4 || !Thps3ProQb.Assigns(tokens, 0, "speed", QbTokenType.Float) ||
            tokens[2].FloatValue != 1f || !Named(tokens[3], "GetTags"))
        {
            throw source.Bad("Unsupported item playback speed.");
        }

        var parents = new Stack<bool>();
        var active = true;
        var inLoop = false;
        var played = false;
        var waited = false;
        var flipped = false;
        var parameter = first ? "Anim1" : "Anim2";
        for (var i = 4; i < tokens.Length;)
        {
            token.ThrowIfCancellationRequested();
            var command = tokens[i++];
            switch (command.Type)
            {
                case QbTokenType.KeywordIf:
                    parents.Push(active);
                    if (active)
                    {
                        active = Condition(tokens, ref i, first, parentFlipped, source);
                    }

                    continue;
                case QbTokenType.KeywordElse:
                    if (!parents.TryPeek(out var parent))
                    {
                        throw source.Bad("Unmatched shop item else.");
                    }

                    active = parent && !active;
                    continue;
                case QbTokenType.KeywordEndIf:
                    if (!parents.TryPop(out active))
                    {
                        throw source.Bad("Unmatched shop item endif.");
                    }

                    continue;
            }
            if (!active)
            {
                continue;
            }

            if (command.Type == QbTokenType.KeywordBegin && !inLoop && parents.Count == 0)
            {
                inLoop = true;
                continue;
            }
            if (command.Type == QbTokenType.KeywordRepeat && inLoop && played && waited && parents.Count == 0)
            {
                return flipped;
            }

            if (!inLoop && Named(command, "Obj_Flip"))
            {
                flipped = !flipped;
                continue;
            }
            if (inLoop && !played && Named(command, "Obj_PlayAnim"))
            {
                object[] expected = first
                    ? ["Anim", QbTokenType.Equals, QbTokenType.Arg, parameter, "NoRestart", QbTokenType.Arg, "Cycle",
                        "speed", QbTokenType.Equals, QbTokenType.Arg, "speed"]
                    : ["Anim", QbTokenType.Equals, QbTokenType.Arg, parameter, "Cycle", "NoRestart",
                        "speed", QbTokenType.Equals, QbTokenType.Arg, "speed"];
                if (!Consume(tokens, ref i, expected))
                {
                    throw source.Bad("Unsupported item animation arguments.");
                }

                played = true;
                continue;
            }
            if (inLoop && played && !waited && Named(command, "wait") && Consume(tokens, ref i, 1, "game", "frame"))
            {
                waited = true;
                continue;
            }
            throw source.Bad("Unsupported active command in the shop item's sync loop.");
        }
        throw source.Bad("Incomplete shop item sync loop.");
    }

    private static bool Condition(ReadOnlySpan<QbToken> tokens, ref int i, bool first, bool parentFlipped, Thps3ProQb source)
    {
        if (i + 1 < tokens.Length && Named(tokens[i], "GotParam") && tokens[i + 1].Type == QbTokenType.Name)
        {
            var name = tokens[i + 1].NameChecksum;
            i += 2;
            return name == QbChecksum.HashLower("Anim1") || name == QbChecksum.HashLower("Anim2") ||
                   name == QbChecksum.HashLower("Cycle") || name == QbChecksum.HashLower("DoNotTurnOff");
        }
        if (Consume(tokens, ref i, QbTokenType.Arg, "ParentId", QbTokenType.Colon, "Flipped"))
        {
            return parentFlipped;
        }

        if (Consume(tokens, ref i, QbTokenType.Arg, "ParentId", QbTokenType.Colon, "AnimEquals", QbTokenType.Arg, "Anim1"))
        {
            return first;
        }

        if (Consume(tokens, ref i, QbTokenType.Arg, "ParentId", QbTokenType.Colon, "AnimEquals", QbTokenType.Arg, "Anim2"))
        {
            return !first;
        }

        throw source.Bad("Unknown active shop item condition.");
    }

    private static bool Named(QbToken command, string name) => Thps3ProQb.Named(command, name);

    private static bool Consume(ReadOnlySpan<QbToken> tokens, ref int i, params object[] pattern)
    {
        if (tokens.Length - i < pattern.Length || !Matches(tokens.Slice(i, pattern.Length), pattern))
        {
            return false;
        }

        i += pattern.Length;
        return true;
    }

    private static bool Matches(ReadOnlySpan<QbToken> tokens, params object[] pattern)
    {
        if (tokens.Length != pattern.Length)
        {
            return false;
        }

        for (var i = 0; i < pattern.Length; i++)
        {
            var token = tokens[i];
            var match = pattern[i] switch
            {
                string name => Named(token, name),
                QbTokenType type => token.Type == type,
                int integer => token.Type == QbTokenType.Integer && token.IntValue == integer,
                _ => false
            };
            if (!match)
            {
                return false;
            }
        }
        return true;
    }
}
