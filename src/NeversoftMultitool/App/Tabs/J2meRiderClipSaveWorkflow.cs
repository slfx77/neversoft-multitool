// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.WinUI.Workflows;

namespace NeversoftMultitool;

/// <summary>Saves the captured Models rider selection to one lossless animation ZIP.</summary>
internal static class J2meRiderClipSaveWorkflow
{
    internal static async Task SaveAsync(MeshFileEntry? entry, J2meRiderPosePreview preview,
        ScopedWindowWorkflowServices status)
    {
        if (entry?.J2meRider is not { } rider || preview.CaptureClipExport(entry) is not { } captured)
        {
            return;
        }

        var (source, clipId, mirror, token) = captured;
        var name = FormattableString.Invariant($"{rider.OwnerName}_rider_clip_{clipId:D3}{(mirror ? "_mirror" : "")}");
        var fileType = status.Localization.Language.Catalog.GetString("Models.PgRider.ClipZipFileType");
        try
        {
            var path = await status.PickSaveFileAsync(name, fileType, [".zip"], token);
            if (path is null || token.IsCancellationRequested)
            {
                return;
            }

            var frameCount = await Task.Run(() => J2meRiderClipExporter.Export(path, source, clipId, mirror, token), token);
            if (!token.IsCancellationRequested)
            {
                status.SetStatusResource("Models.PgRider.ClipExported", frameCount, Path.GetFileName(path));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
    }
}
