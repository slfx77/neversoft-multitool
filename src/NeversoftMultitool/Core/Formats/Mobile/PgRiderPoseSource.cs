// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>One decoded Proving Ground handset rider with source clip IDs and selectable native phases.</summary>
internal sealed class PgRiderPoseSource : IJ2meRiderPoseSource
{
    private readonly PgBodyData _data;
    private readonly PgPoseRenderProfile _profile;
    private readonly PgBodyClip[] _clips;
    private readonly int?[] _firstPhases;

    private PgRiderPoseSource(PgBodyFile file, string? protectedPath, CancellationToken token)
    {
        _data = file.Data;
        _profile = PgPoseRenderProfiles.Find(file);
        ClipExportSourcePaths = protectedPath is null ? null : [protectedPath];
        // Separate logical clip IDs may share a record but have different component-order transitions.
        var byOffset = _data.Clips.ToDictionary(clip => clip.Offset);
        _clips = _data.ClipOffsets.Select(offset => byOffset[offset]).ToArray();
        ClipIds = Enumerable.Range(0, _clips.Length).ToArray();
        _firstPhases = new int?[_clips.Length];
        for (var i = 0; i < _clips.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var clip = _clips[i];
            _firstPhases[i] = clip.Keys.FirstOrDefault(key => PgPoseEvaluator.SupportsPhase(clip, key.Phase, token))?.Phase;
        }

        DefaultClipId = Array.FindIndex(_firstPhases, phase => phase.HasValue);
        if (DefaultClipId < 0)
        {
            throw new InvalidDataException("The Proving Ground rider has no supported authored phase.");
        }
    }

    internal int ClipCount => _clips.Length;
    public IReadOnlyList<int> ClipIds { get; }
    public int DefaultClipId { get; }
    public int DefaultPhase => _firstPhases[DefaultClipId]!.Value;
    public IReadOnlyList<string?>? ClipExportSourcePaths { get; }

    internal static PgRiderPoseSource Open(AssetSource package, string expectedPackageHash, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedPackageHash);
        var file = PgBodyFile.Read(package, expectedPackageHash, token);
        var protectedPath = package is ArchiveAssetSource member ? member.Backend.ArchivePath : package.FileSystemPath;
        return new PgRiderPoseSource(file, protectedPath, token);
    }

    internal PgBodyClip GetClip(int clipId) => _clips[clipId];
    public J2meRiderClipTiming? GetClipTiming(int clipId)
    {
        if ((uint)clipId >= (uint)_clips.Length || _clips[clipId].DurationUnits50Ms is < 1 or > sbyte.MaxValue)
        {
            return null;
        }

        // At speed stat 1 the original runtime's speed coefficient contributes zero.
        var clip = _clips[clipId];
        return J2meRiderClipTiming.FromDurationUnits(clip.DurationUnits50Ms, clip.Mode);
    }

    public int? GetInitialPhase(int clipId) => _firstPhases[clipId];
    public IEnumerable<(int Index, int Phase)> GetKeys(int clipId) =>
        GetClip(clipId).Keys.Select(key => (key.Index, key.Phase));
    internal bool SupportsClip(int clipId) => GetInitialPhase(clipId).HasValue;
    public bool SupportsPhase(int clipId, int phase) => PgPoseEvaluator.SupportsPhase(GetClip(clipId), phase);

    public DecodedImage RenderDefault(CancellationToken token = default) =>
        Render(DefaultClipId, DefaultPhase, false, token);

    public DecodedImage Render(int clipId, int phase, bool mirror, CancellationToken token = default) =>
        RenderFrame(clipId, phase, mirror, nativeViewport: false, token);

    public DecodedImage RenderPlaybackFrame(int clipId, int phase, bool mirror, CancellationToken token = default) =>
        RenderFrame(clipId, phase, mirror, nativeViewport: true, token);

    private DecodedImage RenderFrame(int clipId, int phase, bool mirror, bool nativeViewport, CancellationToken token)
    {
        var plan = PgPoseRenderer.Plan(_data, _profile, new PgPoseState(clipId, phase, mirror), nativeViewport, token);
        return new DecodedImage(plan.View.Width, plan.View.Height, PgPoseRenderer.Render(plan, token));
    }

    public void SavePng(string path, DecodedImage image, CancellationToken token = default) =>
        TransactionalOutputFile.WriteTransactionally(path, ClipExportSourcePaths ?? [],
            temporary => File.WriteAllBytes(temporary, PngExporter.Encode(image, token)), token);
}
