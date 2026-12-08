// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Animation;

/// <summary>The pose one still picture of a flat super (a super without HIER) shows.</summary>
/// <remarks>
///     The engine draws a flat super's parts only from clip records (Apocalypse 0x8007F340 -> 0x80084578; the THPS1
///     prototype likewise): it has no rest layout, and the object table's positions are never drawn. A still picture
///     therefore shows the first frame of the file's first clip. Which clip the game shows first is not read; the
///     first is a choice, stated in docs/formats/psx-animation.md.
/// </remarks>
internal static class PsxFlatSuperPose
{
    /// <summary>Decodes the file's first clip for a flat super.</summary>
    /// <param name="source">The model file, whose bank is beside it or inside it.</param>
    /// <param name="file">The parsed model.</param>
    /// <param name="data">The model file's bytes.</param>
    /// <param name="token">Cancels before and after the clip is decoded.</param>
    /// <returns>The clip, or null when the file is not a flat super or its bank has no clip that fits it.</returns>
    internal static PsxAnimationClip? ReadOptionalClip(AssetSource source, PsxMeshFile file, byte[] data,
        CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(data);
        token.ThrowIfCancellationRequested();
        if (!file.IsSuperModel || file.HasHierarchy)
        {
            return null;
        }

        var bank = PsxAnimationBank.TryProbe(source, data, file.Objects.Count);
        if (bank is not { MatchesTargetBoneCount: true } || bank.AnimFile.Entries.Count == 0)
        {
            return null;
        }

        var decoded = PsxAnimationBank.Decode(bank, file.Objects.Count, [new PsxAnimationBankSelection(0, "anim_0")]);
        token.ThrowIfCancellationRequested();
        return decoded.Animations.Count == 1
            ? new PsxAnimationClip(decoded.Animations[0].Name, decoded.Animations[0].Animation)
            : null;
    }
}
