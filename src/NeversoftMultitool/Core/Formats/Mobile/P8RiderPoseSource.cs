// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>The handset's rider assembly, addressed by its authored clip IDs and 16-bit phases.</summary>
internal sealed class P8RiderPoseSource : IJ2meRiderPoseSource
{
    private readonly P8PoseAssemblyFile _file;
    private readonly Dictionary<int, P8PoseClip> _clips;

    private P8RiderPoseSource(P8PoseAssemblyFile file)
    {
        _file = file;
        var byOffset = file.Poses.Clips.ToDictionary(clip => clip.Offset);
        _clips = file.Poses.ClipReferences.ToDictionary(reference => reference.Id, reference => byOffset[reference.ClipOffset]);
        ClipIds = file.Poses.ClipReferences.Select(reference => reference.Id).ToArray();
    }

    internal static bool IsOriginal(AssetSource package, CancellationToken token) =>
        P8PoseAssemblyFile.IsOriginal(package, token);

    internal static P8RiderPoseSource Open(AssetSource package, CancellationToken token) =>
        TryOpen(package, token) ?? throw new InvalidDataException("The source has no registered Project 8 handset rider.");

    internal static P8RiderPoseSource? TryOpen(AssetSource package, CancellationToken token) =>
        P8PoseAssemblyFile.TryRead(package, token) is { } file ? new P8RiderPoseSource(file) : null;

    public IReadOnlyList<int> ClipIds { get; }
    public int DefaultClipId => 3;
    public int DefaultPhase => 0;
    public IReadOnlyList<string?> ClipExportSourcePaths => _file.SourcePaths;

    public J2meRiderClipTiming? GetClipTiming(int clipId) =>
        _clips.TryGetValue(clipId, out var clip) && clip.DefaultDurationMilliseconds == clip.DurationUnits50Ms * 50
            ? J2meRiderClipTiming.FromDurationUnits(clip.DurationUnits50Ms, clip.Mode)
            : null;

    public int? GetInitialPhase(int clipId)
    {
        if (!_clips.TryGetValue(clipId, out var clip) || clip.Mode is not (0 or 2))
        {
            return null;
        }

        return clip.Keys.FirstOrDefault(key => SupportsPhase(clipId, key.Phase))?.Phase;
    }

    public IEnumerable<(int Index, int Phase)> GetKeys(int clipId) =>
        _clips[clipId].Keys.Select(key => (key.Index, key.Phase));

    public bool SupportsPhase(int clipId, int phase)
    {
        if (phase is < 0 or > ushort.MaxValue || !_clips.TryGetValue(clipId, out var clip) || clip.Mode is not (0 or 2))
        {
            return false;
        }

        try
        {
            _ = P8PoseEvaluator.Evaluate(_file.Poses, clipId, phase);
            return true;
        }
        catch (InvalidDataException)
        {
            // Some authored keys select a zero-width native interpolation interval.
            return false;
        }
    }

    public DecodedImage RenderDefault(CancellationToken token = default) =>
        Render(DefaultClipId, DefaultPhase, false, token);

    public DecodedImage Render(int clipId, int phase, bool mirror, CancellationToken token = default) =>
        RenderFrame(clipId, phase, mirror, viewport: false, token);

    public DecodedImage RenderPlaybackFrame(int clipId, int phase, bool mirror, CancellationToken token = default) =>
        RenderFrame(clipId, phase, mirror, viewport: true, token);

    private DecodedImage RenderFrame(int clipId, int phase, bool mirror, bool viewport, CancellationToken token)
    {
        var plan = P8PoseAssemblyRenderer.Plan(_file, new P8PoseRenderRequest(clipId, phase, mirror, viewport), token);
        return new DecodedImage(plan.View.Width, plan.View.Height, P8PoseAssemblyRenderer.Render(plan, token));
    }

    public void SavePng(string path, DecodedImage image, CancellationToken token = default) =>
        TransactionalOutputFile.WriteTransactionally(path, ClipExportSourcePaths,
            temporary => File.WriteAllBytes(temporary, PngExporter.Encode(image, token)), token);
}
