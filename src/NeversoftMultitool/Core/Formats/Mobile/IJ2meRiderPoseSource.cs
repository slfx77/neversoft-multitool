// SPDX-License-Identifier: 0BSD
using Slfx77.Multitool.Core.Media;

namespace NeversoftMultitool.Core.Formats.Mobile;

internal interface IJ2meRiderPoseSource
{
    IReadOnlyList<int> ClipIds { get; }
    int DefaultClipId { get; }
    int DefaultPhase { get; }
    bool UsesMilliseconds => false;

    /// <summary>Original paths protected by fixed-view clip export, or null when that export is unavailable.</summary>
    IReadOnlyList<string?>? ClipExportSourcePaths => null;

    /// <summary>Authored key times for a millisecond clip whose pose holds between keys.</summary>
    IReadOnlyList<int>? GetClipExportStepMilliseconds(int clipId) => null;

    J2meRiderClipTiming? GetClipTiming(int clipId);
    int? GetInitialPhase(int clipId);
    IEnumerable<(int Index, int Phase)> GetKeys(int clipId);
    bool SupportsPhase(int clipId, int phase);
    DecodedImage RenderDefault(CancellationToken token = default);
    DecodedImage Render(int clipId, int phase, bool mirror, CancellationToken token = default);
    DecodedImage RenderPlaybackFrame(int clipId, int phase, bool mirror, CancellationToken token = default);
    void SavePng(string path, DecodedImage image, CancellationToken token = default);
}
