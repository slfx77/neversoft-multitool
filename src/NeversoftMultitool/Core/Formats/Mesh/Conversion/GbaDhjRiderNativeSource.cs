// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>A cartridge-selected rigid-part rider, its paired original skin and the displayed pose clip.</summary>
internal sealed record GbaDhjRiderNativeSource(GbaDhjRiderCatalog.Rider Rider, GbaDhjSkin.Skin Skin, int PoseClip)
    : ModelNativeSource(ModelSourceKind.GbaModel)
{
    internal GbaSkaterPortrait? Portrait { get; set; }
    internal bool HasUnboundPalette { get; set; }

    internal static ModelDocument Parse(MeshImportRequest request, byte[] record, byte[] rom)
    {
        var token = request.CancellationToken;
        var rider = GbaDhjRiderCatalog.TryResolve(rom, record, token)
            ?? throw new InvalidDataException("The Downhill Jam rider entry does not match a unique original model in rom.gbarom.");
        var skin = GbaDhjSkin.TryRead(rom, rider.Model)
            ?? throw new InvalidDataException("The Downhill Jam rider's adjacent skin resource could not be decoded.");
        var poses = GbaDhjRiderCatalog.ReadPoses(rom)
            ?? throw new InvalidDataException("The original Downhill Jam rider pose directory is incomplete.");
        var selection = request.GbaAnimationIndices;
        if (selection is { Count: > 1 }) throw new InvalidDataException("Select one Downhill Jam rider clip per model document.");
        var animate = selection is { Count: 1 };
        var clip = animate ? selection![0] : GbaDhjRiderCatalog.PreviewClip;
        if ((uint)clip >= poses.ClipCount) throw new InvalidDataException($"Missing Downhill Jam rider clip {clip}.");
        var native = new GbaDhjRiderNativeSource(rider, skin, clip);
        token.ThrowIfCancellationRequested();
        if (animate)
            return GbaDhjAnimatedModelWriter.TryBuild(rom, rider.Model, poses, clip, rider.DisplayName, native, token)
                ?? throw new InvalidDataException($"Downhill Jam rider clip {clip} has no supported pose records.");
        var firstPose = GbaDhjModel.ReadPoseFrame(rom, poses, clip, 0);
        return GbaDhjModelGeometryWriter.Build(rom, rider.Model, firstPose, rider.DisplayName, native: native);
    }
}
