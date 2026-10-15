namespace NeversoftMultitool.Core.Formats.Rle;

/// <summary>Captures one original bitmap input, interpretation and planned output before a job begins.</summary>
/// <param name="Source">The exact file or archive occurrence retained through the job by its caller.</param>
/// <param name="Width">Optional RLE/BMR width; self-described inputs ignore it.</param>
/// <param name="OutputPath">The output assigned by the complete batch's bitmap path planner.</param>
/// <param name="FailurePolicy">The captured GUI recovery or CLI exception-propagation policy.</param>
internal sealed record BitmapConversionRequest(AssetSource Source, int? Width, string OutputPath,
    BitmapConversionFailurePolicy FailurePolicy = BitmapConversionFailurePolicy.RecoverExpectedFailures)
{
    /// <summary>Gets the admitted action's observer for original failures before recovery or cancellation normalization.</summary>
    /// <remarks>The observer retains known prerequisites without cleanup and must not throw. It does not change
    /// returned outcomes, CLI propagation policy or the existing optional cancellation-retirement callback.</remarks>
    internal Action<Exception>? CaptureInputFailure { get; init; }

    /// <summary>Gets a job-local collector for failed inputs before cooperative cancellation is normalized.</summary>
    /// <remarks>The sequential GUI worker invokes this only for a marked thrown cancellation. The collector retains
    /// identity without disposing inputs; its owning action drains the worker before retiring inputs and its source.</remarks>
    internal Action<IAsyncDisposable>? RetainCancellationRetirement { get; init; }
}
