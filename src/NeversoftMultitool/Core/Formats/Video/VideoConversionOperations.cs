using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Video;

/// <summary>Registers the same executable batch implementation for video GUI and CLI jobs.</summary>
internal static class VideoConversionOperations
{
    /// <summary>The invariant executable identifier; it does not replace existing CLI command names.</summary>
    internal const string BatchId = "video.convert.batch";

    /// <summary>Creates an immutable-after-registration registry with the existing optional CLI test adapter.</summary>
    /// <param name="convertOverride">The CLI's existing synchronous test converter; null uses production routing.</param>
    /// <returns>A registry that executes Shared's sequential operation through the NMT format adapter.</returns>
    internal static CapabilityRegistry Create(Func<string, string, CancellationToken, SfdConvertResult>? convertOverride = null)
    {
        var registry = new CapabilityRegistry();
        registry.Register<SequentialOperationRequest<VideoConversionRequest, SfdConvertResult>,
            IReadOnlyList<SequentialOperationItemResult<VideoConversionRequest, SfdConvertResult>>>(
            new OperationCapability(BatchId, "Video.Convert", ["video"], ["windows", "linux", "macos"], ["ffmpeg"]),
            new SequentialOperation<VideoConversionRequest, SfdConvertResult>(new VideoConversionOperation(convertOverride)));
        return registry;
    }
}
