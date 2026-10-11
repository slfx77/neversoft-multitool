using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Audio;

/// <summary>Preserves the shared process retirement marker through existing audio conversion adapters.</summary>
internal static class AudioProcessRetirement
{
    /// <summary>Identifies a process or ordered prerequisite owner that must retire before input release.</summary>
    /// <param name="failure">The completed operation failure whose markers are being propagated.</param>
    /// <returns>Whether the known Shared marker retains an asynchronous owner.</returns>
    internal static bool HasRetirement(Exception failure)
    {
        return failure.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable;
    }

    /// <summary>Retains another exact prerequisite after the existing process and earlier stages.</summary>
    /// <param name="failure">The original failure carrying the fully published upstream owner.</param>
    /// <param name="prerequisite">The owned input or cursor, which must not be disposed separately on success.</param>
    /// <returns>True when ownership was transferred; false when there is no upstream retirement marker.</returns>
    internal static bool RetainPrerequisite(Exception failure, IAsyncDisposable prerequisite)
    {
        ArgumentNullException.ThrowIfNull(prerequisite);
        if (failure.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable upstream)
        {
            return false;
        }

        failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(upstream, prerequisite);
        return true;
    }

    /// <summary>Restores the caller token without losing the original failure's retained ownership or diagnostics.</summary>
    /// <param name="failure">The original processing or linked-token cancellation failure.</param>
    /// <param name="cancellationToken">The caller's original token.</param>
    /// <param name="message">The existing route's cancellation message, or the default cancellation message.</param>
    /// <returns>The original cancellation when its token matches, otherwise a translation preserving all Data.</returns>
    internal static OperationCanceledException TranslateCancellation(Exception failure,
        CancellationToken cancellationToken, string? message = null)
    {
        if (failure is OperationCanceledException canceled && canceled.CancellationToken == cancellationToken)
        {
            return canceled;
        }

        var translated = new OperationCanceledException(message, failure, cancellationToken);
        foreach (var key in failure.Data.Keys)
        {
            translated.Data[key] = failure.Data[key];
        }
        return translated;
    }
}
