using System.Collections.ObjectModel;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Registers existing GBA clip and batch execution without changing parsing, publication or source ownership.</summary>
internal static class GbaClipExportOperations
{
    /// <summary>Immutable output format and executable/display metadata shared by item and batch registration.</summary>
    private static readonly ReadOnlyCollection<(
        MeshOutputFormat Format, string ItemId, string ItemNameKey, string BatchId, string BatchNameKey)> _formats =
        Array.AsReadOnly<(
            MeshOutputFormat Format, string ItemId, string ItemNameKey, string BatchId, string BatchNameKey)>(
        [
            (MeshOutputFormat.Glb, "model.export.gba-clip.glb", "Model.Export.GbaClip.Glb",
                "model.export.gba-clips.glb", "Model.Export.GbaClips.Glb"),
            (MeshOutputFormat.Blend, "model.export.gba-clip.blend", "Model.Export.GbaClip.Blend",
                "model.export.gba-clips.blend", "Model.Export.GbaClips.Blend"),
            (MeshOutputFormat.Both, "model.export.gba-clip.both", "Model.Export.GbaClip.Both",
                "model.export.gba-clips.both", "Model.Export.GbaClips.Both")
        ]);

    /// <summary>Registers every declared clip and batch format around one original handler without reading sources.</summary>
    /// <param name="registry">The application registry composed before workflow execution.</param>
    /// <exception cref="ArgumentNullException">The registry is null.</exception>
    /// <exception cref="ArgumentException">A declared operation identifier is already registered.</exception>
    internal static void Register(CapabilityRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        Register(registry, new GbaClipExportOperation());
    }

    /// <summary>Registers the same item and batch metadata around a borrowed original clip handler.</summary>
    /// <param name="registry">The application registry composed before workflow execution.</param>
    /// <param name="operation">The existing handler, including any borrowed publisher or writer delegates.</param>
    /// <exception cref="ArgumentNullException">The registry or handler is null.</exception>
    /// <exception cref="ArgumentException">A declared operation identifier is already registered.</exception>
    /// <remarks>Registration does not acquire sources, create jobs, prepare clips or locate Blender.
    /// All batch state remains local to the original batch execution.</remarks>
    internal static void Register(CapabilityRegistry registry, GbaClipExportOperation operation)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(operation);
        foreach (var format in _formats)
        {
            RegisterItemFormat(registry, format, operation);
            RegisterBatchFormat(registry, format, operation);
        }
    }

    /// <summary>Registers one original batch handler through the same declaration used by production and worker dispatch.</summary>
    /// <param name="registry">The application or single-batch registry.</param>
    /// <param name="format">The declared GLB, Blender or combined output choice.</param>
    /// <param name="handler">The existing borrowed per-clip executable used by the original batch.</param>
    /// <exception cref="ArgumentNullException">The registry or handler is null.</exception>
    /// <exception cref="ArgumentException">The operation identifier is already registered.</exception>
    /// <exception cref="NotSupportedException">The output format has no declared registration.</exception>
    internal static void RegisterBatch(CapabilityRegistry registry, MeshOutputFormat format,
        IExecutableOperation<GbaClipExportRequest, GbaClipExportResult> handler)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(handler);
        foreach (var declared in _formats)
        {
            if (declared.Format == format)
            {
                RegisterBatchFormat(registry, declared, handler);
                return;
            }
        }
        throw new NotSupportedException($"Unsupported output format: {format}");
    }

    /// <summary>Executes an original CLI clip request without introducing a publication observer.</summary>
    /// <param name="request">The borrowed original clip and output plan.</param>
    /// <param name="cancellationToken">The original CLI processing token.</param>
    /// <returns>The existing complete result or explicit skip diagnostic.</returns>
    /// <exception cref="Exception">The original parser, writer or cancellation failure propagates unchanged.</exception>
    internal static GbaClipExportResult Execute(GbaClipExportRequest request,
        CancellationToken cancellationToken = default) => Execute(request, null, cancellationToken);

    /// <summary>Runs the matching clip registration synchronously while retaining confirmed writer observations.</summary>
    /// <param name="request">The exact borrowed clip, names, options and export intent.</param>
    /// <param name="onPublished">The borrowed observer receiving each normally returned writer result.</param>
    /// <param name="cancellationToken">The original CLI processing token.</param>
    /// <returns>The existing complete result or explicit skip diagnostic.</returns>
    /// <exception cref="Exception">The original parser, writer, observer or cancellation failure propagates unchanged.</exception>
    /// <remarks>Use only from the existing CLI or processing-worker boundary, never the UI thread.</remarks>
    internal static GbaClipExportResult Execute(GbaClipExportRequest request,
        Action<MeshExportResult>? onPublished, CancellationToken cancellationToken = default) =>
        ExecuteAsync(request, onPublished, cancellationToken).GetAwaiter().GetResult();

    /// <summary>Executes the original clip request asynchronously without introducing a publication observer.</summary>
    /// <param name="request">The exact borrowed clip and output plan.</param>
    /// <param name="cancellationToken">The original processing token.</param>
    /// <returns>The matching registration's original clip result.</returns>
    /// <exception cref="Exception">The original parser, writer or cancellation failure propagates unchanged.</exception>
    internal static Task<GbaClipExportResult> ExecuteAsync(GbaClipExportRequest request,
        CancellationToken cancellationToken = default) => ExecuteAsync(request, null, cancellationToken);

    /// <summary>Executes one declared clip registration with the original request and publication observer.</summary>
    /// <param name="request">The borrowed original clip, including Viewer or Interchange intent.</param>
    /// <param name="onPublished">The borrowed observer receiving confirmed writer returns.</param>
    /// <param name="cancellationToken">The original processing token forwarded unchanged.</param>
    /// <returns>The original handler task, including skipped clips or complete output accounting.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="Exception">The original parser, writer, observer or cancellation failure propagates unchanged.</exception>
    /// <remarks>Only the matching registration is constructed. Unknown formats retain the original handler's
    /// processing and failure behavior. The caller retains all source prerequisites until the task drains.</remarks>
    internal static Task<GbaClipExportResult> ExecuteAsync(GbaClipExportRequest request,
        Action<MeshExportResult>? onPublished, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        foreach (var format in _formats)
        {
            if (request.Format != format.Format)
            {
                continue;
            }
            var registry = new CapabilityRegistry();
            RegisterItemFormat(registry, format, new GbaClipExportOperation());
            return registry.ExecuteAsync<GbaClipExportOperationRequest, GbaClipExportResult>(format.ItemId,
                new GbaClipExportOperationRequest(request, onPublished), cancellationToken);
        }
        return new GbaClipExportOperation().ExecuteAsync(request, onPublished, cancellationToken);
    }

    /// <summary>Executes the matching batch registration while retaining the original fail-stop and cancellation receipts.</summary>
    /// <param name="requests">The original ordered clips retained by the caller's existing source leases.</param>
    /// <param name="format">The captured output choice shared by the admitted clip plan.</param>
    /// <param name="cancellationToken">The original processing token retained in any cancellation receipt.</param>
    /// <returns>The original batch result after its selected clip processing drains.</returns>
    /// <exception cref="ArgumentNullException">The clip plan is null.</exception>
    /// <exception cref="ArgumentException">An admitted clip differs from the registered output format.</exception>
    /// <remarks>Do not replace the caller's existing scheduling token. Cancellation before processing still
    /// returns the original batch failure receipt. Unknown formats use the original batch without new admission.</remarks>
    internal static Task<GbaClipExportBatchResult> ExecuteBatchAsync(IReadOnlyList<GbaClipExportRequest> requests,
        MeshOutputFormat format, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(requests);
        foreach (var declared in _formats)
        {
            if (format != declared.Format)
            {
                continue;
            }
            var registry = new CapabilityRegistry();
            RegisterBatchFormat(registry, declared, new GbaClipExportOperation());
            return registry.ExecuteAsync<IReadOnlyList<GbaClipExportRequest>, GbaClipExportBatchResult>(
                declared.BatchId, requests, cancellationToken);
        }
        return new GbaClipExportBatchOperation(new GbaClipExportOperation()).ExecuteAsync(requests, cancellationToken);
    }

    /// <summary>Uses one item declaration and admission implementation for composition and single-clip dispatch.</summary>
    /// <param name="registry">The application or single-item registry.</param>
    /// <param name="format">The immutable output and executable/display metadata.</param>
    /// <param name="operation">The unchanged borrowed clip handler.</param>
    private static void RegisterItemFormat(CapabilityRegistry registry,
        (MeshOutputFormat Format, string ItemId, string ItemNameKey, string BatchId, string BatchNameKey) format,
        GbaClipExportOperation operation)
    {
        registry.Register<GbaClipExportOperationRequest, GbaClipExportResult>(
            new OperationCapability(format.ItemId, format.ItemNameKey, ["model"], ["windows", "linux", "macos"],
                format.Format == MeshOutputFormat.Glb ? [] : ["blender"]),
            new GbaClipFormatExportOperation(format.Format, operation));
    }

    /// <summary>Uses one batch declaration and admission implementation for production, borrowed handlers and worker dispatch.</summary>
    /// <param name="registry">The application or single-batch registry.</param>
    /// <param name="format">The immutable output and executable/display metadata.</param>
    /// <param name="handler">The original borrowed per-clip handler.</param>
    private static void RegisterBatchFormat(CapabilityRegistry registry,
        (MeshOutputFormat Format, string ItemId, string ItemNameKey, string BatchId, string BatchNameKey) format,
        IExecutableOperation<GbaClipExportRequest, GbaClipExportResult> handler)
    {
        registry.Register<IReadOnlyList<GbaClipExportRequest>, GbaClipExportBatchResult>(
            new OperationCapability(format.BatchId, format.BatchNameKey, ["model"], ["windows", "linux", "macos"],
                format.Format == MeshOutputFormat.Glb ? [] : ["blender"]),
            new GbaClipBatchFormatExportOperation(format.Format, handler));
    }
}
