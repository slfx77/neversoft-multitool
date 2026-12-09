// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Exports the prepared Downhill Jam handset rider through the ordinary model writers.</summary>
internal static class DhjHandsetRiderExport
{
    internal static MeshExportResult Write(DhjLevelCatalog catalog, DhjHandsetRider rider, MeshExportRequest request,
        Action<MeshExportResult>? onPublished)
    {
        var document = catalog.BuildRider(rider, null, request.CancellationToken);
        return ModelExportOperations.Execute(document, new MeshExportRequest
        {
            OutputDirectory = request.OutputDirectory,
            OutputStem = string.IsNullOrWhiteSpace(request.OutputStem) ? rider.Id : request.OutputStem,
            Format = request.Format,
            BlenderHelperPath = request.BlenderHelperPath,
            ProtectedSourcePaths = catalog.SourceInputs.ToArray(),
            CancellationToken = request.CancellationToken
        }, onPublished);
    }
}
