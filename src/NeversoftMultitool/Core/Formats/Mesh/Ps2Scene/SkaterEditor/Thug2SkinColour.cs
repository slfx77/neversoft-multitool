// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.SkaterEditor;

/// <summary>Gives the bare skin of a skater of Underground 2 or American Wasteland the colour of the head.</summary>
/// <remarks>
///     Read from the games' programs: <c>ModelPropagateHeadColor</c> at 0x132238 in SLUS-20965 and at 0x1405B0 in SLUS-21295.
/// </remarks>
internal static class Thug2SkinColour
{
    private static readonly uint MaleHead = QbChecksum.HashLower("skater_m_head");
    private static readonly uint FemaleHead = QbChecksum.HashLower("skater_f_head");
    private static readonly uint Torso = QbChecksum.HashLower("bare_torso");
    private static readonly uint MaleHands = QbChecksum.HashLower("skater_m_hands");
    private static readonly uint FemaleHands = QbChecksum.HashLower("skater_f_hands");
    private static readonly uint MaleLegs = QbChecksum.HashLower("skater_m_lower_legs");
    private static readonly uint FemaleLegs = QbChecksum.HashLower("skater_f_lower_legs");
    private static readonly uint Shoes = QbChecksum.HashLower("shoes");
    private static readonly uint Body = QbChecksum.HashLower("body");

    private static readonly uint Choice = QbChecksum.HashLower("desc_id");
    private static readonly uint Nothing = QbChecksum.HashLower("none");
    private static readonly uint Hands = QbChecksum.HashLower("hands");
    private static readonly uint BareHands = QbChecksum.HashLower("bare_hands");
    private static readonly uint BareFeet = QbChecksum.HashLower("bare_feet");

    private static readonly string[] Channels = ["h", "s", "v"];

    /// <summary>Writes the head's colour into the parts of the skater that show skin.</summary>
    /// <param name="scripts">The game's scripts.</param>
    /// <param name="appearance">The skater, after the outfit rules have run.</param>
    internal static void Apply(ThugSkaterScripts scripts, ThugSkaterAppearance appearance)
    {
        var isMale = appearance.Slot(MaleHead) is not null;
        var head = isMale ? MaleHead : FemaleHead;
        if (appearance.Slot(head) is not { } choice || Colour(choice, scripts.Option(head, appearance)) is not { } colour)
        {
            return;
        }

        if (isMale && appearance.Slot(Torso) is { } torso && torso.Value(Choice) is uint shown && shown != Nothing)
        {
            Write(torso, colour);
        }

        // Gloves keep their own colour. American Wasteland marks the hands, and the gloves without fingers, instead of naming them.
        var handSlot = isMale ? MaleHands : FemaleHands;
        if (appearance.Slot(handSlot) is { } hands
            && ((hands.Value(Choice) is uint worn && worn == Hands)
                || (scripts.Option(handSlot, appearance)?.Fields.Flags.Contains(BareHands) ?? false)))
        {
            Write(hands, colour);
        }

        Write(appearance.Slot(isMale ? MaleLegs : FemaleLegs), colour);
        if (scripts.Option(Shoes, appearance)?.Fields.Flags.Contains(BareFeet) ?? false)
        {
            Write(appearance.Slot(Shoes), colour);
        }

        Write(appearance.Slot(Body), colour);
    }

    private static int[]? Colour(QbScriptParameters choice, ThugSkaterOption? option)
    {
        // A colour the player chose counts even when the choice says to use the head's own.
        var own = choice.Value(Channels[0]) is int;
        var colour = Channels.Select(channel => own ? choice.Value(channel) as int? : option?.Integer("default_" + channel)).ToArray();
        return colour.All(channel => channel is not null) ? [.. colour.OfType<int>()] : null;
    }

    private static void Write(QbScriptParameters? slot, int[] colour)
    {
        if (slot is null)
        {
            return;
        }

        for (var i = 0; i < Channels.Length; i++)
        {
            slot.Set(Channels[i], colour[i]);
        }

        slot.Set("use_default_hsv", 0);
    }
}
