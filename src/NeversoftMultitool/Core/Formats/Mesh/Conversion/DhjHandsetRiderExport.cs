// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Media.Models;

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

    /// <summary>Publishes the independently editable original tracks through Shared's GLB writer.</summary>
    internal static MeshExportResult WriteAnimation(DhjLevelCatalog catalog, DhjHandsetRider rider, string simulationLoop,
        MeshExportRequest request, Action<MeshExportResult>? onPublished)
    {
        var token = request.CancellationToken;
        var document = catalog.BuildRiderRig(rider, simulationLoop, 0, null, token);
        var outputPath = Path.GetFullPath(Path.Combine(request.OutputDirectory, $"{rider.Id}-{simulationLoop}.glb"));
        var writer = new ModelGlbWriter();
        var options = new ModelConvertOptions(overwrite: true);
        var environment = writer.PreflightAsync(options.WriterOptions, token).AsTask().GetAwaiter().GetResult();
        var plan = writer.Plan(document, environment, options, token);
        IReadOnlyList<string> warnings = [];
        TransactionalOutputFile.WriteTransactionallyOwned(outputPath, catalog.SourceInputs.ToArray(), stagedPath =>
        {
            var result = writer.WriteAsync(new ModelWriteRequest(plan, stagedPath), token).GetAwaiter().GetResult();
            if (result.Outcome != ModelItemOutcome.Converted)
            {
                throw new InvalidDataException(result.Reason ?? "The Downhill Jam rider GLB was not written.");
            }
            warnings = result.Fidelity.Rows
                .Where(static row => row.Outcome is ModelFidelityOutcome.Degraded or ModelFidelityOutcome.Dropped)
                .Select(static row => $"{row.FeatureId} | {row.ReasonCode} | {row.Description}")
                .ToArray();
        }, ".glb", token);

        var published = new MeshExportResult
        {
            OutputPaths = [outputPath],
            Triangles = document.Meshes.SelectMany(static mesh => mesh.Primitives)
                .Sum(static primitive => primitive.Indices.Count / 3),
            MaterialCount = document.Materials.Count,
            TextureCount = document.Images.Count,
            Warnings = warnings
        };
        onPublished?.Invoke(published);
        return published;
    }
}
