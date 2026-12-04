// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Mobile;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Media.Blender;
using Slfx77.Multitool.Media.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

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

    /// <summary>Publishes each selected format directly from the same prepared rider rig.</summary>
    internal static MeshExportResult WriteAnimation(DhjLevelCatalog catalog, DhjHandsetRider rider, string simulationLoop,
        MeshExportRequest request, Action<MeshExportResult>? onPublished)
    {
        var token = request.CancellationToken;
        var document = catalog.BuildRiderRig(rider, simulationLoop, 0, null, token);
        var outputStem = Path.GetFullPath(Path.Combine(request.OutputDirectory, $"{rider.Id}-{simulationLoop}"));
        var sourceInputs = catalog.SourceInputs.ToArray();
        var triangles = document.Meshes.SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.Indices.Count / 3);

        List<string> outputPaths = [];
        List<string> warnings = [];
        if (request.Format is MeshOutputFormat.Glb or MeshOutputFormat.Both)
        {
            Publish(new ModelGlbWriter(), new ModelConvertOptions(overwrite: true));
        }
        if (request.Format is MeshOutputFormat.Blend or MeshOutputFormat.Both)
        {
            var helper = BlenderLocator.Resolve(request.BlenderHelperPath, out var failureReason)
                         ?? throw new InvalidOperationException(failureReason);
            var writerOptions = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["blender"] = Path.GetFullPath(helper)
            };
            Publish(new ModelBlendWriter(),
                new ModelConvertOptions("blend", overwrite: true, writerOptions: writerOptions));
        }
        if (outputPaths.Count == 0)
        {
            throw new NotSupportedException($"Unsupported output format: {request.Format}");
        }

        return Describe(outputPaths, warnings);

        void Publish(IModelWriter writer, ModelConvertOptions options)
        {
            var path = outputStem + "." + writer.Format;
            var writtenWarnings = WriteAnimatedFormat(document, writer, options, path, sourceInputs, token);
            outputPaths.Add(path);
            warnings.AddRange(writtenWarnings);
            onPublished?.Invoke(Describe([path], writtenWarnings));
        }

        MeshExportResult Describe(IReadOnlyList<string> paths, IReadOnlyList<string> fidelityWarnings) => new()
        {
            OutputPaths = paths,
            Triangles = triangles,
            MaterialCount = document.Materials.Count,
            TextureCount = document.Images.Count,
            Warnings = fidelityWarnings
        };
    }

    private static IReadOnlyList<string> WriteAnimatedFormat(SharedModelDocument document, IModelWriter writer,
        ModelConvertOptions options, string outputPath, IReadOnlyList<string?> sourceInputs, CancellationToken token)
    {
        var environment = writer.PreflightAsync(options.WriterOptions, token).AsTask().GetAwaiter().GetResult();
        var plan = writer.Plan(document, environment, options, token);
        var blender = writer.Format == "blend";
        if (blender && !plan.Fidelity.Rows.Any(static row =>
                row.Target.Kind == SceneElementKind.Document && row.FeatureId == "export/blender-route" &&
                row.ReasonCode == "blend-route-direct-actions"))
        {
            throw new NotSupportedException(
                "The installed Blender writer could not plan editable bone actions for this Downhill Jam rider.");
        }

        IReadOnlyList<string> warnings = [];
        TransactionalOutputFile.WriteTransactionallyOwned(outputPath, sourceInputs, stagedPath =>
        {
            var result = writer.WriteAsync(new ModelWriteRequest(plan, stagedPath), token).GetAwaiter().GetResult();
            if (result.Outcome != ModelItemOutcome.Converted)
            {
                throw new InvalidDataException(result.Reason ?? $"The Downhill Jam rider .{writer.Format} was not written.");
            }
            if (blender)
            {
                RequireMeasuredPlayback(document, result.Fidelity);
            }
            warnings = result.Fidelity.Rows
                .Where(static row => row.Outcome is ModelFidelityOutcome.Degraded or ModelFidelityOutcome.Dropped)
                .Select(static row => $"{row.FeatureId} | {row.ReasonCode} | {row.Description}")
                .ToArray();
        }, "." + writer.Format, token);
        return warnings;
    }

    /// <summary>Requires saved-file position and normal measurements for every source action before publication.</summary>
    private static void RequireMeasuredPlayback(SharedModelDocument document, ModelFidelityReport fidelity)
    {
        for (var clip = 0; clip < document.Animations.Count; clip++)
        {
            RequireMeasured("geometry/native-position", "direct-geometry-position-sampled", "position", clip);
            RequireMeasured("geometry/native-normal", "direct-geometry-normal-sampled", "normal direction", clip);
        }

        void RequireMeasured(string feature, string reason, string quantity, int clip)
        {
            var row = fidelity.Rows.SingleOrDefault(row =>
                row.Target.Kind == SceneElementKind.Animation && row.Target.Index == clip && row.FeatureId == feature);
            if (row?.ReasonCode == reason && row.Outcome is ModelFidelityOutcome.Exact or ModelFidelityOutcome.Approximated &&
                row.Bounds is { IsWithinLimit: true })
            {
                return;
            }

            var detail = row is null ? "" : " " + row.Description;
            throw new InvalidDataException(
                $"Blender playback did not establish the saved {quantity} bound for action '{document.Animations[clip].Name}'." +
                detail);
        }
    }
}
