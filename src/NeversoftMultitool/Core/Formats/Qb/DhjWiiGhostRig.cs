// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Qb;

/// <summary>The saved appearance's target rig and its independently authored animation reference.</summary>
internal sealed record DhjWiiGhostRig(uint Profile, uint Skeleton, uint Reference, uint Loader,
    Ps2Skeleton Target, Matrix4x4[] NeutralTransforms, SkaQbKeyBoneMap BoneMap, string Package)
{
    private const string ProfileScript = "scripts/profile_ped.qb.ngc";
    private const uint CreationParams = 0x1E662979;
    private static readonly uint SkeletonType = Key.HashLower(".ske");

    internal static DhjWiiGhostRig Read(string qbPackage, IReadOnlyList<QbStructBuffer.Component> appearance,
        CancellationToken token)
    {
        var values = appearance.Where(static component => component.NameChecksum == CreationParams).Take(2).ToArray();
        if (values is not [{ Value: uint profileKey }])
        {
            throw new InvalidDataException("The saved appearance does not identify a unique creation profile.");
        }

        using var source = File.OpenRead(qbPackage);
        var entries = PakArchive.GetHeaderRelativeWiiPrimaryFileList(source, token);
        var script = DhjWiiGhostAppearance.ReadNamedScript(source, entries, ProfileScript, 256 * 1024, token);
        var profile = script.Global(profileKey)
            ?? throw new InvalidDataException($"The original creation profile {profileKey:X8} is missing.");
        var skeletonKey = profile.Require("SkeletonName").Key;
        var referenceKey = profile.Require("ReferenceChecksum").Key;
        var loader = profile.Require("AnimName").Key;

        var install = DhjWiiGhostAppearance.RequireInstallRoot(qbPackage);
        var path = Path.Combine(install, "worlds", "Global", "global.pak.ngc");
        using var global = File.OpenRead(path);
        var rigs = PakArchive.GetHeaderRelativeWiiPrimaryFileList(global, token);
        var reference = ReadRig(global, rigs, referenceKey, token);
        var target = skeletonKey == referenceKey ? reference : ReadRig(global, rigs, skeletonKey, token);
        return new(profileKey, skeletonKey, referenceKey, loader, target.Skeleton, target.NeutralTransforms,
            SkaQbKeyBoneMap.Create(reference.Skeleton, target.Skeleton), path);
    }

    private static (Ps2Skeleton Skeleton, Matrix4x4[] NeutralTransforms) ReadRig(
        Stream input, IReadOnlyList<ArchiveEntry> entries, uint key,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var matches = entries.Where(entry => entry.PakTypeHash == SkeletonType && entry.PakAssetChecksum == key)
            .Take(2).ToArray();
        if (matches is not [var match])
        {
            throw new InvalidDataException($"The original Wii skeleton {key:X8} is missing or ambiguous.");
        }

        var data = DhjWiiGhostAppearance.ReadMember(input, match, 32 * 1024);
        var skeleton = ThawSkeletonFile.TryParseWii(data, out var neutralTransforms)
            ?? throw new InvalidDataException($"The original Wii skeleton {key:X8} is not a complete Wii v2 bind pose.");
        return (skeleton, neutralTransforms);
    }
}
