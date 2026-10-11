using NeversoftMultitool.Core.Formats.Gba;
using Slfx77.Multitool.Media.Models;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Executes the single GBA clip parser and writers used by GUI and CLI, preserving their distinct export intent.</summary>
/// <remarks>Sources and output paths remain caller-owned. A returned publication is not undone by later cancellation.</remarks>
internal sealed class GbaClipExportOperation : IExecutableOperation<GbaClipExportRequest, GbaClipExportResult>
{
    /// <summary>Invokes the synchronous game parser and writer on the caller's processing thread.</summary>
    /// <param name="request">Captured clip, original source and output policy.</param>
    /// <param name="cancellationToken">Existing job token; checked before parsing and before publication.</param>
    /// <returns>The confirmed writer result or explicit skip diagnostic.</returns>
    /// <exception cref="Exception">The original parsing, writing or cancellation failure propagates unchanged.</exception>
    public Task<GbaClipExportResult> ExecuteAsync(GbaClipExportRequest request,
        CancellationToken cancellationToken = default) => Task.FromResult(Execute(request, cancellationToken));

    /// <summary>Parses one clip and preserves the original viewer or interchange filename, geometry and writer behavior.</summary>
    /// <param name="request">Borrowed source and captured output options, including independent import and export stems.</param>
    /// <param name="cancellationToken">Existing processing token, never replaced or disposed here.</param>
    /// <returns>Confirmed output paths and metadata, or an explicit diagnostic when a viewer clip is skipped.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="Exception">Original parser, output or cancellation failures propagate; successful earlier files remain.</exception>
    internal static GbaClipExportResult Execute(GbaClipExportRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        var document = BuildDocument(request.Source, request.FileName, request.DocumentStem,
            request.ClipIndex, cancellationToken);
        if (request.Intent == GltfExportIntent.Viewer && document.Animations.Count == 0)
        {
            return new(MeshExportResult.Empty, "The selected GBA animation clip did not decode.");
        }

        var clipName = document.Animations.Count > 0
            ? document.Animations[0].Name
            : FallbackClipName(request.Source, request.ClipIndex);
        var stem = $"{request.OutputStem ?? document.Name}__{SanitizeClipName(clipName)}";
        if (request.Intent == GltfExportIntent.Viewer && request.Format == MeshOutputFormat.Glb)
        {
            // Preserve the GUI's Viewer graph and direct filename publication, rather than the CLI's Interchange graph.
            var (glb, triangles) = ModelExportService.BuildGlbBytes(document);
            if (glb is null || triangles == 0)
            {
                return new(MeshExportResult.Empty, "The selected GBA animation clip produced no GLB geometry.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            var outputPath = Path.Combine(request.OutputDirectory, stem + ".glb");
            File.WriteAllBytes(outputPath, glb);
            return new(new MeshExportResult { OutputPaths = [outputPath], Triangles = triangles }, null);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var exported = ModelExportService.Export(document, new MeshExportRequest
        {
            OutputDirectory = request.OutputDirectory,
            OutputStem = stem,
            Format = request.Format,
            BlenderHelperPath = request.BlenderHelperPath,
            CancellationToken = cancellationToken
        });
        return new(exported, exported.OutputPaths.Count == 0
            ? "The selected GBA animation clip produced no output." : null);
    }

    /// <summary>Builds the original single-clip document without filtering out its static-pose fallback.</summary>
    /// <param name="source">Borrowed character and ROM companion source.</param>
    /// <param name="fileName">Original model filename.</param>
    /// <param name="stem">Original import stem.</param>
    /// <param name="clipIndex">Exact native clip index.</param>
    /// <param name="token">Existing processing token forwarded to the parser.</param>
    /// <returns>The complete original game document; animation admission remains with the caller's export intent.</returns>
    /// <exception cref="Exception">The original parser failure propagates.</exception>
    internal static ModelDocument BuildDocument(AssetSource source, string fileName, string stem,
        int clipIndex, CancellationToken token = default) => new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = fileName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.GbaModel,
            GbaAnimationIndices = [clipIndex],
            CancellationToken = token
        });

    /// <summary>Preserves the CLI's source-proven name for a playable clip that remains in a single pose.</summary>
    /// <param name="source">Original model source with its original companion lookup.</param>
    /// <param name="clipIndex">Selected native clip index.</param>
    /// <returns>The existing ROM-derived name or anonymous clip fallback.</returns>
    private static string FallbackClipName(AssetSource source, int clipIndex)
    {
        var rom = source.TryReadCompanion(GbaLevelCarver.RomEntryName);
        return rom is null ? $"anim_{clipIndex}" : GbaRiderClips.ExportName(rom, clipIndex, source.ReadBytes());
    }

    /// <summary>Preserves the original ASCII filename policy without changing duplicate or empty-name behavior.</summary>
    /// <param name="name">Original decoded clip name.</param>
    /// <returns>ASCII letters and digits with other characters replaced by underscores and outer underscores removed.</returns>
    private static string SanitizeClipName(string name) =>
        new string(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_').ToArray()).Trim('_');
}
