using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Core.Playback;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Stages the original DSP input and proves its complete supported content before native playback can start.</summary>
internal static class DspPlaybackPreparation
{
    /// <summary>Reuses bounded encoded staging and retires its full-content validator before transferring the prepared file.</summary>
    /// <remarks>Unsupported bytes decline only after cleanup. Known failed closes retain the prepared file and caller source lease.</remarks>
    internal static async Task<PreparedMediaFile?> TryPrepareAsync(AssetSource source, string originalFileName,
        long expectedLength, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(originalFileName);
        var prepared = await AudioPlaybackPreparation.PrepareAsync(source, originalFileName, expectedLength,
            cancellationToken).ConfigureAwait(false);
        DspAudioSource? validator = null;
        var retiringValidator = false;
        var validatorRetired = false;
        try
        {
            validator = new DspAudioSource(new FileStream(prepared.FilePath, FileMode.Open, FileAccess.Read,
                FileShare.Read, 4096, FileOptions.SequentialScan), cancellationToken: cancellationToken);
            retiringValidator = true;
            await validator.DisposeAsync().ConfigureAwait(false);
            validatorRetired = true;
            cancellationToken.ThrowIfCancellationRequested();
            return prepared;
        }
        catch (Exception failure)
        {
            var failedInput = failure.Data[IMediaDecoderProvider.PartialDecoderDataKey] as IAsyncDisposable;
            var input = failedInput ?? validator;
            var retirement = input is null ? new MediaInputOwner(prepared) : new MediaInputOwner(input, prepared);
            if (failedInput is not null || retiringValidator && !validatorRetired)
            {
                failure.Data[AudioPlaybackPreparation.RetirementDataKey] = retirement;
                failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey] = prepared.FilePath;
                throw;
            }
            var cleanupFailed = false;
            try { await retirement.DisposeAsync().ConfigureAwait(false); }
            catch (Exception cleanup)
            {
                cleanupFailed = true;
                failure.Data[AudioPlaybackPreparation.RetirementDataKey] = retirement;
                failure.Data[AudioPlaybackPreparation.PreparedFilePathDataKey] = prepared.FilePath;
                failure.Data[AudioPlaybackPreparation.CleanupFailureDataKey] = cleanup;
            }
            if (cleanupFailed)
            {
                throw;
            }
            if (DspAudioSource.IsUnrecognizedInput(failure))
            {
                cancellationToken.ThrowIfCancellationRequested();
                return null;
            }
            throw;
        }
    }
}
