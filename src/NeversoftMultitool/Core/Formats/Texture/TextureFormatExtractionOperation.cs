using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Admits one declared texture format before delegating to the existing extraction implementation.</summary>
internal sealed class TextureFormatExtractionOperation :
    IExecutableOperation<TextureExtractionRequest, TextureExtractionResult>
{
    /// <summary>The exact existing texture format accepted by this registration.</summary>
    private readonly TextureFileFormat _format;

    /// <summary>The unchanged exporter borrowed without taking source or job ownership.</summary>
    private readonly TextureExtractionOperation _operation;

    /// <summary>Captures one declared format and the application's existing exporter.</summary>
    /// <param name="format">The exact registered texture format.</param>
    /// <param name="operation">The unchanged handler shared by these registrations.</param>
    /// <exception cref="ArgumentNullException">The handler is null.</exception>
    internal TextureFormatExtractionOperation(TextureFileFormat format, TextureExtractionOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        _format = format;
        _operation = operation;
    }

    /// <summary>Rejects a foreign format before source access, preserving the request and original token.</summary>
    /// <param name="request">The caller-owned source, original names and complete output options.</param>
    /// <param name="cancellationToken">The original conversion token forwarded to the unchanged handler.</param>
    /// <returns>The original handler's task with its counters, skipped state and applicable failure message.</returns>
    /// <exception cref="ArgumentNullException">The request or source is null.</exception>
    /// <exception cref="ArgumentException">The request does not match this declared format.</exception>
    /// <exception cref="OperationCanceledException">The original conversion token is canceled.</exception>
    public Task<TextureExtractionResult> ExecuteAsync(TextureExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        if (request.Format != _format)
        {
            throw new ArgumentException($"Texture operation for '{_format}' does not accept format '{request.Format}'.",
                nameof(request));
        }
        return _operation.ExecuteAsync(request, cancellationToken);
    }
}
