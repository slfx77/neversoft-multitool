using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Texture.XbxScene;

namespace NeversoftMultitool.CLI;

/// <summary>Assembles the native Windows skin, its selected rig, and one clip for the normal model exporters.</summary>
internal static class SkaThps4PcSkin
{
    /// <summary>Reads the selected rig and its own installation's archetype bind pose.</summary>
    internal static Ps2Skeleton LoadBindPose(string skeletonPath, string? texturePath, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!skeletonPath.EndsWith(".ske", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.Ska.Thps4PcRig"));
        }
        var skeleton = SkaCommand.LoadSkeleton(skeletonPath);
        if (skeleton.Version != 1)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.Ska.Thps4PcRig"));
        }
        if (texturePath != null &&
            (!Thps4PcDatTextureFile.IsCandidateFileName(texturePath) || !Thps4PcDatTextureFile.Parse(texturePath).Success))
        {
            throw new InvalidDataException(CliHelp.Get("CLI.Console.Ska.Thps4PcTexture"));
        }

        // V1 skeletons store hierarchy only. The bind belongs to the skeleton's
        // archetype in this install, independently of the selected clip's directory.
        var posePath = SkaDefaultPoseResolver.FindInstalledWindowsPose(skeletonPath) ?? throw MissingPose(skeletonPath);
        token.ThrowIfCancellationRequested();
        var pose = Thps4PcDatAnimationFile.ParseExact(File.ReadAllBytes(posePath), SkaCommand.FindCompressTable(posePath));
        if (pose.BoneTracks.Length != skeleton.Bones.Length || !HasKeys(pose))
        {
            throw MissingPose(skeletonPath);
        }
        return Ps2SkeletonDefaultPose.EnrichWithDefaultPose(skeleton, pose);
    }

    private static bool HasKeys(SkaAnimation clip) =>
        clip.BoneTracks.Any(track => track.RotationKeys.Length > 0 || track.TranslationKeys.Length > 0);

    private static InvalidDataException MissingPose(string skeletonPath) =>
        new(CliHelp.Format("CLI.Console.Ska.Thps4PcPose", Path.GetFileName(skeletonPath)));
}
