// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NameHash = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Tells a PlayStation character file that shows a figure from one that shows a prop such as a turret.</summary>
/// <remarks>
///     The rule is established for the Spider-Man builds only, whose shell.bin lists the figures of the character
///     viewer and whose part names are in the name table. A file with no such shell.bin beside it is a figure, as
///     every character file was before the rule.
/// </remarks>
internal static class PsxCharacterSubject
{
    /// <summary>The two head parts whose names do not end in Head01: rhino.psx's and swat.psx's.</summary>
    private static readonly uint[] OtherHeadNames = [NameHash.Hash("Spidey_Rhino_Head"), NameHash.Hash("Spidey_Swat_Head01")];

    /// <summary>What follows a figure's name prefix in its head's name: Spider-Man's Head01 and a Tony Hawk skater's head.</summary>
    private static readonly string[] HeadNameEnds = ["Head01", "head"];

    /// <summary>The ends of the name of a figure's lowest body part, such as Spidey_Mysterio_Hips01.</summary>
    private static readonly string[] HipsNameEnds = ["_Hips01", "_Pelvis01"];

    /// <summary>
    ///     Whether a character file shows a figure rather than a prop: no Spider-Man shell.bin was read for it, the
    ///     character biographies list it, the build's character viewer has a row for it, or one of its parts is a head
    ///     or the hips.
    /// </summary>
    /// <param name="native">The parsed file and the shell.bin tables beside it.</param>
    /// <param name="fileName">The model file's name, such as <c>henchman.psx</c>.</param>
    /// <param name="inCharacterRoster">Whether the row was bound to a character of the biographies (charbio.dat).</param>
    /// <returns>True for a figure.</returns>
    internal static bool IsFigure(PsxNativeSource native, string fileName, bool inCharacterRoster)
    {
        ArgumentNullException.ThrowIfNull(native);
        ArgumentNullException.ThrowIfNull(fileName);
        return native.SpiderManShell is not { } shell || inCharacterRoster ||
               shell.FindViewerRow(Path.GetFileNameWithoutExtension(fileName)) is not null ||
               HasAHeadPart(native.File) || HasAHipsPart(native.File);
    }

    /// <summary>Whether some part is named as a head (<see cref="HeadParts" />).</summary>
    /// <param name="file">The parsed file.</param>
    /// <returns>True when a head part is found.</returns>
    internal static bool HasAHeadPart(PsxMeshFile file) => HeadParts(file).Length != 0;

    /// <summary>
    ///     The parts named as a head: a part's name cut after one of its underscores and followed by Head01
    ///     (Spidey_OcThug_Hips01 gives Spidey_OcThug_Head01, Brock_Hips01 gives Brock_Head01) or by head, as a Tony Hawk
    ///     skater names its parts (hawk_pelvis gives hawk_head), or one of <see cref="OtherHeadNames" />.
    /// </summary>
    /// <param name="file">The parsed file.</param>
    /// <returns>
    ///     The mesh indices of the head parts in file order, each an index into
    ///     <see cref="PsxMeshFile.MeshNameHashes" />; empty when no part is named as a head. Every part with a head's
    ///     name is listed, whether or not an import draws it.
    /// </returns>
    /// <remarks>Only the cut name must be in the name table; the head is compared by its hash.</remarks>
    internal static int[] HeadParts(PsxMeshFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var parts = file.MeshNameHashes.ToHashSet();
        var heads = OtherHeadNames.Where(parts.Contains).ToHashSet();
        foreach (var part in parts)
        {
            if (NameHash.TryResolve(part) is not { } name)
            {
                continue;
            }

            for (var cut = name.IndexOf('_'); cut >= 0; cut = name.IndexOf('_', cut + 1))
            {
                foreach (var ending in HeadNameEnds)
                {
                    var head = NameHash.Hash(name[..(cut + 1)] + ending);
                    if (parts.Contains(head))
                    {
                        heads.Add(head);
                    }
                }
            }
        }

        if (heads.Count == 0)
        {
            return [];
        }

        var found = new List<int>();
        for (var mesh = 0; mesh < file.MeshNameHashes.Length; mesh++)
        {
            if (heads.Contains(file.MeshNameHashes[mesh]))
            {
                found.Add(mesh);
            }
        }

        return [.. found];
    }

    /// <summary>
    ///     Whether some part is named as the hips: its name in the name table ends in _Hips01 or _Pelvis01. Mysterio's
    ///     head is no part of his file (mysterio.psx and mystview.psx), but Spidey_Mysterio_Hips01 is.
    /// </summary>
    /// <param name="file">The parsed file.</param>
    /// <returns>True when a hips part is found.</returns>
    internal static bool HasAHipsPart(PsxMeshFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        foreach (var part in file.MeshNameHashes)
        {
            if (NameHash.TryResolve(part) is { } name &&
                HipsNameEnds.Any(end => name.EndsWith(end, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }
}
