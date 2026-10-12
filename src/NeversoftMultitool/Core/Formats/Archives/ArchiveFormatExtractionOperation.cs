using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Admits one declared archive format before delegating to the existing extraction implementation.</summary>
internal sealed class ArchiveFormatExtractionOperation :
    IExecutableOperation<ArchiveExtractionRequest, ArchiveExtractionResult>
{
    /// <summary>The exact existing extraction format accepted by this registration.</summary>
    private readonly ArchiveExtractionFormat _format;

    /// <summary>The unchanged extractor borrowed without taking input or job ownership.</summary>
    private readonly ArchiveExtractionOperation _operation;

    /// <summary>Captures one declared format and the application's existing extractor.</summary>
    /// <param name="format">The exact registered extraction route.</param>
    /// <param name="operation">The unchanged handler shared by these registrations.</param>
    /// <exception cref="ArgumentNullException">The handler is null.</exception>
    internal ArchiveFormatExtractionOperation(ArchiveExtractionFormat format, ArchiveExtractionOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _format = format;
        _operation = operation;
    }

    /// <summary>Rejects a foreign format before input or lease access, preserving the request and original token.</summary>
    /// <param name="request">The caller-owned input plan, optional retained lease and original progress callback.</param>
    /// <param name="cancellationToken">The original extraction token forwarded to the unchanged handler.</param>
    /// <returns>The original handler's task after extraction and progress callbacks finish.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="ArgumentException">The request does not match this declared format.</exception>
    /// <exception cref="OperationCanceledException">The original extraction token is canceled.</exception>
    public Task<ArchiveExtractionResult> ExecuteAsync(ArchiveExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Format != _format)
        {
            throw new ArgumentException($"Archive operation for '{_format}' does not accept format '{request.Format}'.",
                nameof(request));
        }
        return _operation.ExecuteAsync(request, cancellationToken);
    }
}
