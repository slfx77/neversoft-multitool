using NeversoftMultitool.Core.Formats.Texture.Pvr;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Texture;

/// <summary>Preserves the texture GUI's per-item recovery policy while Shared owns concurrent scheduling.</summary>
internal sealed class TextureBatchExtractionOperation :
    IExecutableOperation<TextureExtractionRequest, TextureExtractionAttempt>
{
    /// <summary>Executes the existing registered format route without interpreting names or owning its source.</summary>
    /// <param name="request">The captured original source, names and output options.</param>
    /// <param name="cancellationToken">The existing parallel worker token forwarded to the exporter.</param>
    /// <returns>The original GUI scalar result and applicable recovered original failure.</returns>
    /// <exception cref="OperationCanceledException">The exporter cancels cooperatively without retained input cleanup.</exception>
    /// <remarks>Marked PVR cleanup failures remain original per-item failures before the parallel loop can normalize
    /// cancellation. The completed observer captures their retirement ahead of the batch's source lease.</remarks>
    public Task<TextureExtractionAttempt> ExecuteAsync(TextureExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var result = TextureExtractionOperations.Execute(request, cancellationToken);
            // The previous GUI tuple discarded an ordinary format-specific error string.
            return Task.FromResult(new TextureExtractionAttempt(new TextureExtractionResult(
                result.TotalTextures, result.TexturesWritten, result.Skipped, result.Success)));
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested
            && PvrFileDecoder.GetInputRetirement(error) is null)
        {
            throw;
        }
        catch (Exception error)
        {
            return Task.FromResult(new TextureExtractionAttempt(new TextureExtractionResult(
                0, 0, false, false, error.Message), error));
        }
    }
}
