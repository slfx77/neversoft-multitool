namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Dispatches the existing model writers and combines their confirmed export results.</summary>
public static class ModelExportService
{
    /// <summary>Exports the selected formats using the existing GLB and Blender writers.</summary>
    /// <param name="document">The borrowed model document retained by the caller throughout export.</param>
    /// <param name="request">The existing output plan and cancellation token.</param>
    /// <returns>The unchanged single-writer result or combined results after both writers succeed.</returns>
    public static MeshExportResult Export(ModelDocument document, MeshExportRequest request)
    {
        return Export(document, request, null);
    }

    /// <summary>Reports each writer's confirmed result before beginning the next selected writer.</summary>
    /// <param name="document">The borrowed model document retained by the caller throughout export.</param>
    /// <param name="request">The existing output plan and cancellation token.</param>
    /// <param name="onPublished">The borrowed observer, invoked only after a writer returns normally.</param>
    /// <returns>The unchanged single-writer result or original combined result.</returns>
    /// <remarks>Writer and observer failures propagate unchanged; a failed writer is never reported as published.</remarks>
    internal static MeshExportResult Export(ModelDocument document, MeshExportRequest request,
        Action<MeshExportResult>? onPublished)
    {
        return Export(document, request, onPublished, new GltfModelExporter(), new BlendModelExporter());
    }

    /// <summary>Uses borrowed writers to exercise the same dispatch and publication boundary as production.</summary>
    /// <param name="document">The borrowed model document retained throughout export.</param>
    /// <param name="request">The existing output plan and cancellation token.</param>
    /// <param name="onPublished">The borrowed observer, invoked after each successful writer return.</param>
    /// <param name="glbExporter">The borrowed GLB writer; its lifetime stays with the caller.</param>
    /// <param name="blendExporter">The borrowed Blender writer; its lifetime stays with the caller.</param>
    /// <returns>The unchanged single-writer result or original combined result.</returns>
    /// <exception cref="ArgumentNullException">A borrowed writer is null.</exception>
    /// <exception cref="ArgumentException">The effective output stem contains a path or is empty.</exception>
    /// <exception cref="NotSupportedException">The requested output format is unsupported.</exception>
    internal static MeshExportResult Export(ModelDocument document, MeshExportRequest request,
        Action<MeshExportResult>? onPublished, IModelExporter glbExporter, IModelExporter blendExporter)
    {
        ArgumentNullException.ThrowIfNull(glbExporter);
        ArgumentNullException.ThrowIfNull(blendExporter);
        ValidateEffectiveOutputStem(document, request);

        return request.Format switch
        {
            MeshOutputFormat.Glb => ExportSingle(document, request, glbExporter, onPublished),
            MeshOutputFormat.Blend => ExportSingle(document, request, blendExporter, onPublished),
            MeshOutputFormat.Both => ExportBoth(document, request, glbExporter, blendExporter, onPublished),
            _ => throw new NotSupportedException($"Unsupported output format: {request.Format}")
        };
    }

    /// <summary>Builds the existing GLB payload without writing a destination or publishing an output result.</summary>
    /// <param name="document">The borrowed model document.</param>
    /// <returns>The existing writer's GLB bytes and triangle count.</returns>
    public static (byte[]? GlbBytes, int Triangles) BuildGlbBytes(ModelDocument document)
    {
        return new GltfModelExporter().BuildGlbBytes(document);
    }

    /// <summary>Rejects an invalid effective stem before either writer or publication observer executes.</summary>
    /// <param name="document">Supplies the default stem when the request has no explicit stem.</param>
    /// <param name="request">Supplies the explicit output stem when present.</param>
    /// <exception cref="ArgumentException">The effective stem is empty, rooted, or contains a path component.</exception>
    private static void ValidateEffectiveOutputStem(ModelDocument document, MeshExportRequest request)
    {
        var stem = request.OutputStem ?? document.Name;
        if (!string.IsNullOrWhiteSpace(stem)
            && stem is not "." and not ".."
            && !Path.IsPathRooted(stem)
            && !stem.Contains('/')
            && !stem.Contains('\\'))
        {
            return;
        }

        throw new ArgumentException(
            "effective output stem must be a non-empty file-name stem without path components.",
            request.OutputStem is null ? nameof(document) : nameof(request));
    }

    /// <summary>Runs one existing writer and then synchronously reports its confirmed result.</summary>
    /// <param name="document">The borrowed model document.</param>
    /// <param name="request">The unchanged output plan and token.</param>
    /// <param name="exporter">The borrowed selected writer.</param>
    /// <param name="onPublished">The borrowed observer called only after normal writer return.</param>
    /// <returns>The writer's original result.</returns>
    private static MeshExportResult ExportSingle(ModelDocument document, MeshExportRequest request,
        IModelExporter exporter, Action<MeshExportResult>? onPublished)
    {
        var exported = exporter.Export(document, request);
        onPublished?.Invoke(exported);
        return exported;
    }

    /// <summary>Publishes GLB before beginning Blender and retains the existing merge rules after both succeed.</summary>
    /// <param name="document">The borrowed model document retained throughout both writes.</param>
    /// <param name="request">The unchanged output plan and token.</param>
    /// <param name="glbExporter">The borrowed first writer.</param>
    /// <param name="blendExporter">The borrowed second writer.</param>
    /// <param name="onPublished">The borrowed observer called after each normal writer return.</param>
    /// <returns>The original concatenated paths and warnings, with maximum writer accounting.</returns>
    private static MeshExportResult ExportBoth(ModelDocument document, MeshExportRequest request,
        IModelExporter glbExporter, IModelExporter blendExporter, Action<MeshExportResult>? onPublished)
    {
        var glb = ExportSingle(document, request, glbExporter, onPublished);
        var blend = ExportSingle(document, request, blendExporter, onPublished);
        return new MeshExportResult
        {
            OutputPaths = [.. glb.OutputPaths, .. blend.OutputPaths],
            Triangles = Math.Max(glb.Triangles, blend.Triangles),
            MaterialCount = Math.Max(glb.MaterialCount, blend.MaterialCount),
            TextureCount = Math.Max(glb.TextureCount, blend.TextureCount),
            Warnings = [.. glb.Warnings, .. blend.Warnings]
        };
    }
}
