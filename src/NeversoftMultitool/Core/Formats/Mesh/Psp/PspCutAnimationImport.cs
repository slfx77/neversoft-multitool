using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>Revalidates the physical source and authored rig at the final import boundary.</summary>
internal static class PspCutAnimationImport
{
    internal static Prepared Prepare(MeshImportRequest request, PspGeMeshFile mesh)
    {
        request.CancellationToken.ThrowIfCancellationRequested();
        if (request.Source is not ArchiveAssetSource source
            || !PspCutAnimationCatalog.TryRead(source.Backend, out var map) || map == null
            || !PspCutSkinRigResolver.TryPrepare(source.Backend, source.Entry, mesh,
                map.SkinRigs, out var prepared) || prepared == null)
        {
            throw new InvalidDataException("PSP animation requires one exact physical CUT skin/rig owner.");
        }

        if (BitConverter.SingleToInt32Bits(request.WorldzoneScale) != BitConverter.SingleToInt32Bits(1f)
            || !string.IsNullOrWhiteSpace(request.SkeletonPath)
            || request.SkaAnimations is { Count: > 0 } || request.SkaQbKeyBoneMap != null)
        {
            throw new InvalidDataException(
                "Authored PSP CUT animation cannot use a scaled mesh or an external rig/clip override.");
        }

        if (request.PreparedSkeleton is { } selected
            && (!string.Equals(request.PreparedSkeletonSourceName,
                    prepared.Ownership.SkeletonEntryName, StringComparison.OrdinalIgnoreCase)
                || !MatchesRig(selected, prepared.Skeleton)))
        {
            throw new InvalidDataException("The retained PSP mesh rig does not match its authored CUT skeleton.");
        }

        var selectedIndices = request.PspCutAnimationIndices?.ToHashSet();
        if (selectedIndices?.Any(index => index < 0 || index >= map.Segments.Count) == true)
        {
            throw new InvalidDataException("A selected PSP animation segment is outside this CUT's camera domain.");
        }

        var animations = new List<(string Name, SkaAnimation Animation)>();
        var selectedClips = map.Clips.Where(clip =>
                PspCutAnimationCatalog.MatchesSkin(source, clip.Owner)
                && (request.IncludeAllPspCutAnimations || selectedIndices?.Contains(clip.Segment.Index) == true))
            .ToArray();
        if (selectedClips.Length == 0)
        {
            return new Prepared(prepared.Skeleton, animations);
        }

        if (!PspCutObjectMotionCatalog.TryRead(source.Backend, out var motion) || motion == null)
        {
            throw new InvalidDataException("PSP playback requires the authored CUT object-motion domain.");
        }

        map = motion.AnimationCatalog;
        foreach (var clip in map.Clips)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            if (!PspCutAnimationCatalog.MatchesSkin(source, clip.Owner)
                || (!request.IncludeAllPspCutAnimations && selectedIndices?.Contains(clip.Segment.Index) != true))
            {
                continue;
            }
            // A missing parent clip retains prior runtime state. An isolated
            // segment cannot invent that state, or substitute the head OBA.
            if (!TryGetPlacement(motion, clip, out var worldTrack, out var parentClip))
            {
                continue;
            }

            Ps2Skeleton? parentSkeleton = null;
            SkaAnimation? parentAnimation = null;
            if (parentClip != null)
            {
                var owner = parentClip.Owner;
                var entry = source.Backend.Entries.Single(entry => entry.Crc == owner.SkeletonNameChecksum
                                                                   && entry.Offset == owner.SkeletonOffset &&
                                                                   entry.Size == owner.SkeletonSize
                                                                   && string.Equals(entry.Name, owner.SkeletonEntryName,
                                                                       StringComparison.OrdinalIgnoreCase));
                var bytes = source.Backend.ReadEntryBytes(entry);
                if (bytes.LongLength != entry.Size || bytes.Length < 12
                                                   || !PspCutSkeletonFile.TryParse(bytes, out parentSkeleton))
                {
                    throw new InvalidDataException("PSP head placement requires the exact CUT parent skeleton format.");
                }

                parentAnimation = PspCutAnimationCatalog.DecodeGlobal(map, parentClip, parentSkeleton.Bones.Length);
            }

            var animation = PspCutAnimationCatalog.DecodeGlobal(map, clip, prepared.Skeleton.Bones.Length);
            animations.Add(($"{request.OutputStem}_segment_{clip.Segment.Index:D2}",
                PspCutAnimationPlacement.Compose(animation, prepared.Skeleton, worldTrack!, clip.Segment,
                    parentSkeleton, parentAnimation, true, request.CancellationToken)));
        }

        return new Prepared(prepared.Skeleton, animations);
    }

    internal static bool TryGetPlacement(PspCutObjectMotionCatalog.Map map,
        PspCutAnimationCatalog.Clip clip, out SkaBoneTrack? worldTrack,
        out PspCutAnimationCatalog.Clip? parentClip)
    {
        worldTrack = null;
        parentClip = null;
        if (!map.AnimationCatalog.Clips.Any(candidate => ReferenceEquals(candidate, clip))
            || !map.Owners.TryGetValue(clip.Owner.SkinNameChecksum, out var owner))
        {
            return false;
        }

        var bodyKey = owner.ObjectKey;
        if (owner.IsHead)
        {
            if (owner.ParentBodyObjectKey is not { } parentKey)
            {
                return false;
            }

            bodyKey = parentKey;
            var parents = map.AnimationCatalog.Clips.Where(candidate =>
                candidate.Owner.SkinNameChecksum == parentKey && candidate.Segment == clip.Segment).Take(2).ToArray();
            if (parents.Length != 1)
            {
                return false;
            }

            parentClip = parents[0];
        }

        return PspCutObjectMotionCatalog.TryReadObjectTrack(map, clip.Segment, bodyKey, out worldTrack);
    }

    private static bool MatchesRig(Ps2Skeleton left, Ps2Skeleton right)
    {
        if (left.Version != right.Version || left.Flags != right.Flags || left.Bones.Length != right.Bones.Length)
        {
            return false;
        }

        for (var index = 0; index < left.Bones.Length; index++)
        {
            var a = left.Bones[index];
            var b = right.Bones[index];
            if (a.NameChecksum != b.NameChecksum || a.ParentChecksum != b.ParentChecksum
                                                 || a.ParentIndex != b.ParentIndex || a.FlipChecksum != b.FlipChecksum
                                                 || a.LocalRotation != b.LocalRotation ||
                                                 a.LocalTranslation != b.LocalTranslation
                                                 || a.InverseBindMatrix != b.InverseBindMatrix)
            {
                return false;
            }
        }

        return true;
    }

    internal sealed record Prepared(
        Ps2Skeleton Skeleton,
        IReadOnlyList<(string Name, SkaAnimation Animation)> Animations);
}
