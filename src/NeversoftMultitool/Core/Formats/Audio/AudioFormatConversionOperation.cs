using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Admits one declared format before delegating to the existing portable audio conversion implementation.</summary>
internal sealed class AudioFormatConversionOperation : IExecutableOperation<AudioConversionRequest, AudioConvertResult>
{
    /// <summary>The existing format identifier accepted by this registration.</summary>
    private readonly string _format;

    /// <summary>The original format comparison, including WAV's case-insensitive behavior.</summary>
    private readonly StringComparison _comparison;

    /// <summary>The unchanged converter, borrowed without taking source or job ownership.</summary>
    private readonly AudioConversionOperation _operation;

    /// <summary>Captures one declared format and the application's existing converter.</summary>
    /// <param name="format">The exact registered format identifier; only WAV accepts case variants.</param>
    /// <param name="operation">The unchanged audio handler shared by these registrations.</param>
    /// <exception cref="ArgumentException">The format is blank.</exception>
    /// <exception cref="ArgumentNullException">The handler is null.</exception>
    internal AudioFormatConversionOperation(string format, AudioConversionOperation operation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(format);
        ArgumentNullException.ThrowIfNull(operation);
        _format = format;
        _comparison = format == "WAV" ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        _operation = operation;
    }

    /// <summary>Rejects a foreign format before source access, preserving the original request, result and cancellation token.</summary>
    /// <param name="request">The caller-owned source, optional payload, options and complete output plan.</param>
    /// <param name="cancellationToken">The original job token forwarded to the unchanged converter.</param>
    /// <returns>The original handler's task, including its result, notices and retained failure ownership.</returns>
    /// <exception cref="ArgumentNullException">The request or source is null.</exception>
    /// <exception cref="ArgumentException">The request does not match this declared format.</exception>
    /// <exception cref="OperationCanceledException">The original job token is canceled.</exception>
    public Task<AudioConvertResult> ExecuteAsync(AudioConversionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Source);
        cancellationToken.ThrowIfCancellationRequested();
        if (!request.AudioFormat.Equals(_format, _comparison))
        {
            throw new ArgumentException($"Audio operation for '{_format}' does not accept format '{request.AudioFormat}'.",
                nameof(request));
        }
        return _operation.ExecuteAsync(request, cancellationToken);
    }
}
