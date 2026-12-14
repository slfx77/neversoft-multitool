// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>One part of THPS2's Create-A-Skater source model (sk2def.psx), named by its header.</summary>
/// <param name="Index">The part's mesh and bone index in sk2def.psx.</param>
/// <param name="Name">The lower-case part name, such as "longsleve_left_bicep".</param>
/// <param name="Group">The text before the first underscore, such as "longsleve".</param>
/// <param name="BodyPart">The body part the name contains (<see cref="ThpsCreateSourceParts.BodyParts" />), or -1.</param>
internal sealed record ThpsCreateSourcePart(int Index, string Name, string Group, int BodyPart)
{
    /// <summary>The name after the group, such as "left_bicep": the name the retail texture lookup compares.</summary>
    internal string BareName => Name[(Group.Length + 1)..];
}

/// <summary>The parts of the Create-A-Skater source model and the rules that choose them.</summary>
/// <remarks>
///     <para>
///         The editor reads sk2def.psh, lower-cases it and records one part per "sk2defpart_" name: the name runs to
///         the next white space and its group to the first underscore (Create_LoadPSH, THPS2 0x8006D970). Part i is
///         mesh i. A part's body part is the first of the 19 <see cref="BodyParts" /> its name contains
///         (Create_GetAnimIndex, 0x8006D86C); the skater's animated item has one object per body part, in that order.
///     </para>
///     <para>
///         A choice shows every part whose name starts with "&lt;group&gt;_" and contains one of the choice's
///         suffixes (Create_On, 0x80070474): the head choice shows "_head", the shirt choice the eight upper-body
///         parts, the legs choice the seven lower-body parts, and the board always comes from group "default".
///     </para>
/// </remarks>
internal static class ThpsCreateSourceParts
{
    internal const int BodyPartCount = 19;
    internal const int Pelvis = 0;
    internal const int Head = 15;
    internal const string BoardGroup = "default";

    /// <summary>The body-part names, in the order of the skater item's objects (THPS2 BodyPart table).</summary>
    internal static readonly string[] BodyParts =
    [
        "_pelvis", "_right_thigh", "_right_shoe", "_right_shin", "_left_thigh", "_left_shoe", "_left_shin",
        "_stomach", "_chest", "_left_hand", "_left_forearm", "_left_bicep", "_right_hand", "_right_forearm",
        "_right_bicep", "_head", "_board", "_front_wheel", "_back_wheel"
    ];

    internal static readonly string[] HeadSuffixes = ["_head"];

    internal static readonly string[] TorsoSuffixes =
    [
        "_stomach", "_chest", "_left_hand", "_left_forearm", "_left_bicep", "_right_hand", "_right_forearm",
        "_right_bicep"
    ];

    internal static readonly string[] LegSuffixes =
    [
        "_pelvis", "_left_thigh", "_left_shin", "_left_shoe", "_right_thigh", "_right_shin", "_right_shoe"
    ];

    internal static readonly string[] BoardSuffixes = ["_board", "_front_wheel", "_back_wheel"];

    /// <summary>
    ///     The four model slots the builder reserves, in slot order, for the parts its seam stitching joins:
    ///     pelvis to stomach and chest to head (ManualStitchPart, Create_GetModelIndex 0x8006D8E8).
    /// </summary>
    internal static readonly string[] ReservedSlots = ["_pelvis", "_stomach", "_chest", "_head"];

    /// <summary>Reads the part list from sk2def.psh.</summary>
    /// <param name="psh">The header file.</param>
    /// <param name="meshCount">The mesh count of sk2def.psx; the header must name exactly that many parts, in order.</param>
    /// <exception cref="InvalidDataException">The header does not name one part per mesh, in mesh order.</exception>
    internal static IReadOnlyList<ThpsCreateSourcePart> Read(byte[] psh, int meshCount)
    {
        var bones = PshFile.Parse(psh)?.Bones ?? [];
        if (bones.Count != meshCount)
        {
            throw new InvalidDataException($"The part header names {bones.Count} parts for {meshCount} meshes.");
        }

        var parts = new ThpsCreateSourcePart[bones.Count];
        for (var i = 0; i < parts.Length; i++)
        {
            var name = bones[i].Name;
            var underscore = name.IndexOf('_', StringComparison.Ordinal);
            if (bones[i].Index != i || underscore < 1)
            {
                throw new InvalidDataException($"Part {i} of the part header is out of order or has no group.");
            }

            parts[i] = new ThpsCreateSourcePart(i, name, name[..underscore], BodyPartOf(name));
        }

        return parts;
    }

    /// <summary>The first body part <paramref name="name" /> contains, or -1.</summary>
    internal static int BodyPartOf(string name) =>
        Array.FindIndex(BodyParts, part => name.Contains(part, StringComparison.Ordinal));

    /// <summary>Whether a choice of <paramref name="group" /> with <paramref name="suffixes" /> shows the part.</summary>
    internal static bool Shows(ThpsCreateSourcePart part, string group, IEnumerable<string> suffixes) =>
        part.Name.StartsWith(group + "_", StringComparison.Ordinal) &&
        suffixes.Any(suffix => part.Name.Contains(suffix, StringComparison.Ordinal));
}
