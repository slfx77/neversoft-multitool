// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Media.Models;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Publishes a complete THPS3 PS2 roster export with Shared's saved-pose check.</summary>
internal static class SharedThps3SkinGlbExporter
{
    internal static bool TryExport(ModelDocument document, MeshExportRequest request,
        [NotNullWhen(true)] out MeshExportResult? result)
    {
        var token = request.CancellationToken;
        result = null;
        if (!DdmNeutralSceneAdapter.TryAdaptAnimatedThps3ForExport(document, out var scene, out _, token))
        {
            return false;
        }

        var writer = new ModelGlbWriter();
        var options = new ModelConvertOptions("glb", scale: 1, overwrite: true);
        var environment = writer.PreflightAsync(options.WriterOptions, token).GetAwaiter().GetResult();
        var plan = writer.Plan(scene, environment, options, token);
        var outputPath = GltfExporter.PlanOutputPath(request.OutputDirectory, request.OutputStem ?? document.Name);
        var triangleCount = SceneValidation.CountSceneTriangles(scene, token);

        ModelWriteResult Write(string path)
        {
            var completed = writer.WriteAsync(new ModelWriteRequest(plan, path), token).GetAwaiter().GetResult();
            if (completed.Outcome != ModelItemOutcome.Converted)
            {
                throw new InvalidOperationException(completed.Reason ?? "The Shared GLB writer skipped the admitted actor.");
            }
            return completed;
        }

        ModelWriteResult? written = null;
        if (request.ProtectedSourcePaths.Count == 0)
        {
            written = Write(outputPath);
        }
        else
        {
            TransactionalOutputFile.WriteTransactionallyOwned(outputPath, request.ProtectedSourcePaths,
                temporary => written = Write(temporary), temporaryExtension: ".glb", cancellationToken: token);
        }

        var warnings = written!.Fidelity.Rows
            .Where(row => row.FeatureId is "animation/saved-pose-position" or "animation/saved-pose-normal" ||
                          row.Outcome is ModelFidelityOutcome.Degraded or ModelFidelityOutcome.Dropped)
            .Select(row => $"{row.FeatureId} | {row.Outcome} | {row.Description}").ToList();
        warnings.Add("The GLB projects the DFF materials to portable PBR and alpha modes.");
        result = new MeshExportResult
        {
            OutputPaths = [outputPath],
            Triangles = triangleCount,
            MaterialCount = scene.Materials.Count,
            TextureCount = scene.Images.Count,
            Warnings = warnings.AsReadOnly()
        };
        return true;
    }
}
