// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.CLI;

/// <summary>Exports an explicitly selected XbxScene skin, physical rig and decoded action through the model document.</summary>
internal static class SkaXbxSkinExport
{
    /// <summary>Exports a selected PC clip together with the weighted geometry through the model document.</summary>
    internal static MeshExportResult Export(string skinPath, string skeletonPath, Ps2Skeleton skeleton,
        string? texturePath, string stem, SkaAnimation clip, string outputDirectory, MeshOutputFormat format,
        string? blenderHelperPath, CancellationToken token)
    {
        if (clip.BoneTracks.Length != skeleton.Bones.Length || !clip.BoneTracks.Any(track =>
                track.RotationKeys.Length > 0 || track.TranslationKeys.Length > 0))
        {
            throw IncompatibleClip(skinPath, stem);
        }
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(skinPath),
            FileName = Path.GetFileName(skinPath),
            OutputStem = stem,
            SourceKind = ModelSourceKind.XbxScene,
            PreparedSkeleton = skeleton,
            PreparedSkeletonSourceName = Path.GetFileName(skeletonPath),
            TexturePath = texturePath,
            SkaAnimations = [(stem, clip)],
            CancellationToken = token
        });
        if (document.Meshes.Count == 0 || document.Skeletons.Count != 1 || document.Animations.Count != 1 ||
            !document.Animations[0].Channels.Any(channel => channel.KeyCount > 0))
        {
            throw IncompatibleClip(skinPath, stem);
        }
        return SkaCommand.ExportDocument(document, outputDirectory, stem, format, blenderHelperPath, token);
    }

    private static InvalidDataException IncompatibleClip(string skinPath, string stem) =>
        new(CliHelp.Format(Thug2XbxSkinAnimation.IsSkinName(skinPath)
            ? "CLI.Console.Ska.Thug2XbxClip" : "CLI.Console.Ska.Thps4PcClip", stem));
}
