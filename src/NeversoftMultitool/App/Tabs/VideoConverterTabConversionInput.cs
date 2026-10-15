using NeversoftMultitool.Core.Formats.Video;

namespace NeversoftMultitool;

/// <summary>Associates one existing portable video request with its admitted action's stable failure receiver.</summary>
/// <param name="Request">The unchanged occurrence, codec, output and progress request used by the portable operation.</param>
/// <param name="CaptureInputFailure">Retains original failed input prerequisites before GUI cancellation normalization.</param>
internal sealed record VideoConverterTabConversionInput(VideoConversionRequest Request,
    Action<Exception> CaptureInputFailure);
