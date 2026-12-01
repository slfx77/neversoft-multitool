// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.BinaryIO;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Writes the original track and its camera-centered sky as independent editable scenes.</summary>
internal static class DhjLevelExport
{
    internal static MeshExportResult Write(DhjSceneGeometryWriter.Result scene, IEnumerable<string> inputs,
        MeshExportRequest request, Action<MeshExportResult>? onPublished = null)
    {
        var trackStem = request.OutputStem ?? scene.Scene.Name;
        var skyStem = trackStem + "_sky";
        var token = request.CancellationToken;
        var protectedSources = TransactionalOutputFile.PrepareSources(inputs, token);
        foreach (var stem in new[] { trackStem, skyStem })
        {
            if (request.Format is MeshOutputFormat.Glb or MeshOutputFormat.Both)
            {
                protectedSources.RejectAliases(Path.Combine(request.OutputDirectory, stem + ".glb"));
            }
            if (request.Format is MeshOutputFormat.Blend or MeshOutputFormat.Both)
            {
                protectedSources.RejectAliases(Path.Combine(request.OutputDirectory, stem + ".blend"));
            }
        }

        var track = Export(scene.Scene, trackStem);
        var sky = Export(scene.Sky, skyStem);
        return new MeshExportResult
        {
            OutputPaths = [.. track.OutputPaths, .. sky.OutputPaths],
            Triangles = track.Triangles + sky.Triangles,
            MaterialCount = track.MaterialCount + sky.MaterialCount,
            TextureCount = track.TextureCount + sky.TextureCount,
            Warnings = [.. track.Warnings, .. sky.Warnings]
        };

        MeshExportResult Export(ModelDocument document, string stem) => ModelExportOperations.Execute(document,
            new MeshExportRequest
            {
                OutputDirectory = request.OutputDirectory,
                OutputStem = stem,
                Format = request.Format,
                BlenderHelperPath = request.BlenderHelperPath,
                CancellationToken = token
            }, onPublished);
    }
}
