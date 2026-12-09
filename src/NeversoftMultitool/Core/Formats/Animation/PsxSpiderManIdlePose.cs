// SPDX-License-Identifier: 0BSD

using System.Collections.Frozen;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>Chooses and reads the clip a Spider-Man figure stands in, for one still picture of it.</summary>
/// <remarks>
///     <para>
///         The character viewer (final: shell.bin 0x5C54) opens a figure with the first clip of one of its row's first
///         three lists, picked by Rand(3) among the lists the row has, and plays it with RunAnim (EXE 0x8005A18C). In
///         play a figure stands in the clip held in byte +0x294 of its item: the idle routine (EXE 0x8003BEF4) cycles
///         that clip when no other flag is set (0x8003C00C-0x8003C014). The eight bytes from +0x290 are copied from
///         tables in the EXE when the overlay sets the model up, and byte 4 is the idle. In the 2000-9-1 final:
///     </para>
///     <list type="table">
///         <item><term>henchman</term><description>thug.bin +0xAA8 copies 0x800B51D8 = 4, 5, 4, 6, 0: clip 0.</description></item>
///         <item><term>thug</term><description>thug.bin +0xA34 copies 0x800B51B0 = 0, 1, 13, 13, 3: clip 3.</description></item>
///         <item>
///             <term>police, swat</term>
///             <description>cop.bin +0xA3C and +0xA8C copy 0x800B50D0 and 0x800B50F8, both 13, 14, 1, 2, 3: clip 3.</description>
///         </item>
///         <item><term>rhino</term><description>rhino.bin +0x284 copies 0x800B5194 = 1, 2, 0, 0, 0: clip 0.</description></item>
///         <item><term>lizman2</term><description>lizman.bin +0x790 copies 0x800B5160 = 1, 2, 2, 2, 0: clip 0.</description></item>
///         <item><term>symbi_02</term><description>simby.bin +0x6214 copies 0x800B5208 = 1, 2, 0, 0, 0: clip 0.</description></item>
///         <item><term>scorpion</term><description>scorpion.bin +0xA48 copies 0x800B519C = 1, 2, 21, 22, 0: clip 0.</description></item>
///     </list>
///     <para>
///         J. Jonah Jameson never stands still in play. l2a2_t.trg loads Jameson or JJJJ with the jonah overlay, and
///         jonah.bin copies one of two tables whose every slot names the same moving clip: 0x800B5158 = 2, 2, 2, 2, 2
///         (crawling, copied by the constructor at +0x314) and 0x800B5150 = 10, 10, 10, 10, 10 (running, the clip the
///         viewer opens jjjj with). A picture of jjjj uses clip 0, the file's one clip of a single frame, in which he
///         stands with his hands on his hips.
///     </para>
///     <para>
///         Two bosses keep no such table and stand in a clip their own state machine picks when the clip before it ends:
///     </para>
///     <list type="table">
///         <item>
///             <term>docock</term>
///             <description>docock.bin 0x80103294 (state 2, between attacks): clip 5 above 400 health (he starts at 600), else clip 0.</description>
///         </item>
///         <item>
///             <term>superock</term>
///             <description>superock.bin 0x801125B8 (state 2): clip 1 in posture 0, clip 5 in posture 1.</description>
///         </item>
///     </list>
///     <para>
///         A picture of a figure with a viewer row uses that idle (the gameplay idle wins over the viewer's opening
///         clip), and otherwise the first clip of the row's first list, the clip the viewer loops first (ock_suit, which
///         no overlay or EXE code loads). A file without a viewer row keeps the pose its parts are stored in: the
///         tables above are the final's, and nothing read here ties the build of such a file to them.
///     </para>
/// </remarks>
internal static class PsxSpiderManIdlePose
{
    /// <summary>
    ///     The gameplay idle of each figure in the remarks' tables, and jjjj's standing clip, by model file name without
    ///     extension.
    /// </summary>
    private static readonly FrozenDictionary<string, int> GameplayIdles = new Dictionary<string, int>
    {
        ["henchman"] = 0,
        ["thug"] = 3,
        ["police"] = 3,
        ["swat"] = 3,
        ["rhino"] = 0,
        ["lizman2"] = 0,
        ["symbi_02"] = 0,
        ["scorpion"] = 0,
        ["jjjj"] = 0,
        ["docock"] = 5,
        ["superock"] = 1
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>Chooses the clip a still picture of a model file shows.</summary>
    /// <param name="shell">The shell.bin tables beside the file, or null when there are none.</param>
    /// <param name="fileName">The model file's name, such as <c>henchman.psx</c>.</param>
    /// <returns>
    ///     The gameplay idle of a file with a viewer row, else the first clip of the row's first list; null when the file
    ///     has no viewer row, or has no gameplay idle and that list is missing or empty.
    /// </returns>
    internal static int? ChooseClip(PsxSpiderManShell? shell, string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        if (shell?.FindViewerRow(stem) is not { } row)
        {
            return null;
        }

        if (GameplayIdles.TryGetValue(stem, out var idle))
        {
            return idle;
        }

        return row.OpeningLists.Count > 0 && row.OpeningLists[0] is { Count: > 0 } first ? first[0] : null;
    }

    /// <summary>Reads the chosen clip from the file's own animation bank.</summary>
    /// <param name="source">The model file.</param>
    /// <param name="fileName">The model file's name, such as <c>henchman.psx</c>.</param>
    /// <param name="file">The parsed model.</param>
    /// <param name="data">The model file's bytes.</param>
    /// <param name="shell">The shell.bin tables beside the file, or null when there are none.</param>
    /// <param name="token">Cancels before and after the clip is decoded.</param>
    /// <returns>
    ///     The clip, or null when none is chosen, the file is not a figure with a hierarchy, its bank does not number
    ///     every declared clip or lacks the chosen one, or the clip cannot be decoded.
    /// </returns>
    internal static PsxAnimationClip? ReadOptionalClip(AssetSource source, string fileName, PsxMeshFile file,
        byte[] data, PsxSpiderManShell? shell, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(fileName);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(data);
        token.ThrowIfCancellationRequested();
        if (ChooseClip(shell, fileName) is not { } clip || !file.IsSuperModel || !file.HasHierarchy)
        {
            return null;
        }

        // Clip numbers count every declared slot, so a bank that skipped one cannot be numbered.
        var bank = PsxAnimationBank.TryProbe(source, data, file.Objects.Count);
        if (bank is not { MatchesTargetBoneCount: true } ||
            bank.AnimFile.Entries.Count != bank.AnimFile.NumStreamsDeclared || clip >= bank.AnimFile.Entries.Count)
        {
            return null;
        }

        var decoded = PsxAnimationBank.Decode(bank, file.Objects.Count,
            [new PsxAnimationBankSelection(clip, $"anim_{clip}")]);
        token.ThrowIfCancellationRequested();
        return decoded.Animations.Count == 1
            ? new PsxAnimationClip(decoded.Animations[0].Name, decoded.Animations[0].Animation)
            : null;
    }
}
