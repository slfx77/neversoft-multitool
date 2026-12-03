// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Formats.Animation;

internal static class ZodiacRiderClipDiscovery
{
    internal static IReadOnlyList<AnimationProbe> CreateProbes(ArchiveAssetSource source, CancellationToken token)
    {
        var model = ZodiacRiderNativeSource.ReadModel(source, token);
        var probes = new List<AnimationProbe>(model.ClipCount);
        foreach (var clip in GbaThps4RiderModel.ReadClips(model))
        {
            token.ThrowIfCancellationRequested();
            if (clip.TickCount == 0)
            {
                continue;
            }

            var frames = GbaThps4RiderModel.ClipFrames(model, clip);
            var clipSource = new GbaAnimationSource(source, clip.Index, clip.TickCount);
            probes.Add(new AnimationProbe(clipSource, clipSource.Label,
                (clip.TickCount - 1) / ZodiacRiderNativeSource.InspectionTicksPerSecond,
                BoneCount: null, MatchesSkeleton: true, FrameCount: frames.Distinct().Count()));
        }
        return probes;
    }
}
