// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>One decoded Proving Ground handset rider with source clip IDs and selectable native phases.</summary>
internal sealed class PgRiderPoseSource
{
    private readonly PgBodyData _data;
    private readonly PgPoseRenderProfile _profile;
    private readonly PgBodyClip[] _clips;
    private readonly int?[] _firstPhases;
    private readonly string? _protectedPath;

    private PgRiderPoseSource(PgBodyFile file, string? protectedPath, CancellationToken token)
    {
        _data = file.Data;
        _profile = PgPoseRenderProfiles.Find(file);
        _protectedPath = protectedPath;
        // Separate logical clip IDs may share a record but have different component-order transitions.
        var byOffset = _data.Clips.ToDictionary(clip => clip.Offset);
        _clips = _data.ClipOffsets.Select(offset => byOffset[offset]).ToArray();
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
    internal int DefaultClipId { get; }
    internal int DefaultPhase => _firstPhases[DefaultClipId]!.Value;

    internal static PgRiderPoseSource Open(AssetSource package, string expectedPackageHash, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedPackageHash);
        var file = PgBodyFile.Read(package, expectedPackageHash, token);
        var protectedPath = package is ArchiveAssetSource member ? member.Backend.ArchivePath : package.FileSystemPath;
        return new PgRiderPoseSource(file, protectedPath, token);
    }

    internal PgBodyClip GetClip(int clipId) => _clips[clipId];
    internal int? GetInitialPhase(int clipId) => _firstPhases[clipId];
    internal bool SupportsClip(int clipId) => GetInitialPhase(clipId).HasValue;
    internal bool SupportsPhase(int clipId, int phase) => PgPoseEvaluator.SupportsPhase(GetClip(clipId), phase);

    internal DecodedImage RenderDefault(CancellationToken token = default) =>
        Render(DefaultClipId, DefaultPhase, false, token);

    internal DecodedImage Render(int clipId, int phase, bool mirror, CancellationToken token = default)
    {
        var plan = PgPoseRenderer.Plan(_data, _profile, new PgPoseState(clipId, phase, mirror), token: token);
        return new DecodedImage(plan.View.Width, plan.View.Height, PgPoseRenderer.Render(plan, token));
    }

    internal void SavePng(string outputPath, DecodedImage image, CancellationToken token = default) =>
        TransactionalOutputFile.WriteTransactionally(outputPath, [_protectedPath],
            temporary => File.WriteAllBytes(temporary, PngExporter.Encode(image, token)), token);
}
