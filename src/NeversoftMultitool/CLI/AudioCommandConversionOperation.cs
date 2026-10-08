using NeversoftMultitool.Core.Formats.Audio;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.CLI;

/// <summary>Connects the CLI's existing deferred classification policy to the shared sequential runner.</summary>
internal sealed class AudioCommandConversionOperation :
    IExecutableOperation<AudioCommandConversionRequest, AudioConvertResult>
{
    private readonly Func<AudioCommandConversionRequest, CancellationToken, AudioConvertResult> _convert;

    /// <summary>Borrows the unchanged synchronous CLI converter without creating a decoder or source owner.</summary>
    /// <param name="convert">The existing per-file classification and conversion adapter.</param>
    internal AudioCommandConversionOperation(
        Func<AudioCommandConversionRequest, CancellationToken, AudioConvertResult> convert)
    {
        ArgumentNullException.ThrowIfNull(convert);
        _convert = convert;
    }

    /// <summary>Converts this occurrence synchronously and propagates the original result or exception.</summary>
    /// <param name="request">The captured input, planned destination and effective command options.</param>
    /// <param name="cancellationToken">The command's exact token, forwarded to its existing adapter.</param>
    /// <returns>A completed task containing the unchanged decoder result.</returns>
    /// <remarks>No recovery or cancellation translation is added; foreign cancellation retains its original boundary.</remarks>
    public Task<AudioConvertResult> ExecuteAsync(AudioCommandConversionRequest request,
        CancellationToken cancellationToken = default)
        => Task.FromResult(_convert(request, cancellationToken));
}
