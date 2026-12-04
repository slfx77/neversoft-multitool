// SPDX-License-Identifier: 0BSD

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using NeversoftMultitool.Core.BinaryIO;
using Slfx77.Multitool.Core.Models;
using Slfx77.Multitool.Core.Models.Export;
using Slfx77.Multitool.Media.Blender;
using Slfx77.Multitool.Media.Processing.Tools;
using Slfx77.Multitool.Media.Processes;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Publishes source-complete THPS3 PS2 roster skins through Shared's editable action writer.</summary>
internal sealed class SharedThps3SkinBlendExporter
{
    private const double MetresPerSourceUnit = 0.0254;
    private const string BlenderRouteFeature = "export/blender-route";
    private const string DirectActionsReason = "blend-route-direct-actions";

    private readonly ExternalToolVersionProbe _versionProbe = new();

    /// <summary>Declines before a write when the source, helper or pure plan cannot provide editable bones.</summary>
    /// <remarks>The caller retains its source leases. Once writing starts, failures and retirement propagate.</remarks>
    internal bool TryExport(ModelDocument document, MeshExportRequest request, string resolvedHelperPath,
        [NotNullWhen(true)] out MeshExportResult? result)
    {
        result = null;
        var token = request.CancellationToken;
        if (!DdmNeutralSceneAdapter.TryAdaptAnimatedThps3ForExport(document, out var neutral, out _, token))
        {
            return false;
        }

        var helperPath = Path.GetFullPath(resolvedHelperPath);
        var version = _versionProbe.Read(helperPath,
            ExternalToolVersionReaderProfile.FileVersionOrAdjacentVersionDirectory).Version;
        token.ThrowIfCancellationRequested();
        if (version is not null && version < BlenderToolDescriptor.MinimumVersion)
        {
            return false;
        }

        var scene = WithLegacyCoordinates(neutral);
        var options = new ModelConvertOptions("blend", scale: 1 / MetresPerSourceUnit, overwrite: true,
            writerOptions: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["blender"] = helperPath,
                ["editable-bone-actions"] = "true"
            });
        var writer = new ModelBlendWriter(versionProbe: _versionProbe);
        var environment = writer.PreflightAsync(options.WriterOptions, token).AsTask().GetAwaiter().GetResult();
        ModelWritePlan plan;
        try
        {
            plan = writer.Plan(scene, environment, options, token);
        }
        catch (NotSupportedException error) when (error.GetType() == typeof(NotSupportedException) &&
                                                    error.InnerException is null &&
                                                    !SceneBoundResourceFailure.IsResourceFailure(error) &&
                                                    error.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable)
        {
            // The pure planner reports an unsupported source directly. Resource failures and ownership survive.
            token.ThrowIfCancellationRequested();
            return false;
        }

        if (!UsesDirectActions(plan.Fidelity))
        {
            throw new InvalidDataException("The shared Blender writer accepted editable actions without planning that route.");
        }

        var outputPath = Path.Combine(request.OutputDirectory, (request.OutputStem ?? document.Name) + ".blend");
        var triangles = document.TriangleCount > 0
            ? document.TriangleCount
            : document.Meshes.SelectMany(static mesh => mesh.Primitives).Sum(static primitive => primitive.TriangleCount);
        ModelWriteResult? written = null;
        TransactionalOutputFile.WriteTransactionallyOwned(outputPath, request.ProtectedSourcePaths, temporary =>
        {
            var committed = writer.WriteAsync(new ModelWriteRequest(plan, temporary), token).GetAwaiter().GetResult();
            if (committed.Outcome != ModelItemOutcome.Converted)
            {
                throw new InvalidOperationException(committed.Reason ?? "The shared Blender writer skipped the admitted actor.");
            }
            if (!UsesDirectActions(committed.Fidelity))
            {
                throw new InvalidDataException("The shared Blender writer did not publish the planned editable action route.");
            }
            written = committed;
        }, temporaryExtension: ".blend", cancellationToken: token);

        var final = written!;
        var warnings = final.Fidelity.Rows.Where(static row =>
                row.Outcome is ModelFidelityOutcome.Dropped or ModelFidelityOutcome.Degraded ||
                row.FeatureId is BlenderRouteFeature or "export/blender-runtime" ||
                row.Target.Kind == SceneElementKind.Animation &&
                row.FeatureId is "geometry/native-position" or "geometry/native-normal")
            .Select(static row => $"{row.FeatureId} | {row.Outcome} | {row.ReasonCode} | {row.Description}")
            .ToList();
        if (final.Reason is { } reason && !string.IsNullOrWhiteSpace(reason))
        {
            warnings.Add(reason);
        }
        result = new MeshExportResult
        {
            OutputPaths = [outputPath],
            Triangles = triangles,
            MaterialCount = document.Materials.Count,
            TextureCount = document.Textures.Count,
            Warnings = warnings.AsReadOnly()
        };
        return true;
    }

    private static bool UsesDirectActions(ModelFidelityReport fidelity) =>
        fidelity.Rows.Any(static row => row.Target.Kind == SceneElementKind.Document &&
            row.FeatureId == BlenderRouteFeature && row.ReasonCode == DirectActionsReason);

    /// <summary>Preserves the source inches and applies Blender's outer quarter turn once.</summary>
    private static SharedModelDocument WithLegacyCoordinates(SharedModelDocument scene) =>
        new(scene.SourceFormat, scene.Name, scene.Scenes, scene.Nodes, scene.Meshes,
            scene.Materials, scene.Images, scene.Samplers, scene.Animations, scene.DefaultSceneIndex,
            scene.SourceIdentity, scene.ExtrasJson, scene.Skins, scene.Diagnostics,
            new SceneUnits(MetresPerSourceUnit, SceneValueProvenance.ReverseEngineered,
                "The retail SLUS_200.13 actor clump frame uses inches; see the THPS3 SKA handoff."),
            new SceneSourceBasis(Vector3.UnitY, Vector3.UnitZ, provenance: SceneValueProvenance.Assumed,
                evidence: "The existing prepared DFF export adds a +90 degree X rotation for Blender."),
            scene.NativeStates, scene.LayerSets, scene.Palettes, scene.Cameras)
        {
            SourceProvenance = scene.SourceProvenance,
            ReflectedFaces = scene.ReflectedFaces
        };
}
