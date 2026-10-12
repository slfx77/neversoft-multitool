using NeversoftMultitool.Core.Formats.Archives;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Documents;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Connects bounded original Contents to the exact script occurrence and its existing Explore lifetime.</summary>
internal static class ScriptContentReaderFactory
{
    private const string RetirementKey = "ScriptContentReaderFactory.Retirement";

    /// <summary>Admits an unopened reader while retaining the current source generation and original nested inputs.</summary>
    /// <param name="asset">The captured original asset; never resolved again through a root-source path.</param>
    /// <param name="reference">The complete occurrence identity captured during the same Explore scan.</param>
    /// <param name="length">The known nonnegative byte length captured from file or archive metadata.</param>
    /// <param name="lifetime">The already completed scan whose existing source lease retains this asset.</param>
    /// <returns>A caller-owned reader; opening is deferred and dispatched off the UI thread.</returns>
    /// <exception cref="ArgumentNullException">An asset, reference or lifetime is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The declared length is negative.</exception>
    /// <exception cref="ArgumentException">The reference belongs to another source generation's source.</exception>
    /// <exception cref="OperationCanceledException">The captured browsing generation has retired.</exception>
    /// <remarks>Invalid admission acquires no lease. Construction failures retain their original identity; if cleanup
    /// also fails, GetRetirement exposes the same input for explicit retry before the caller retires its source.</remarks>
    internal static async Task<AssetContentReader> CreateAsync(AssetSource asset, AssetReference reference,
        long length, ExploreSourceLifetime lifetime)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(lifetime);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var snapshot = lifetime.Snapshot;
        if (!StringComparer.Ordinal.Equals(reference.SourceId, snapshot.Source.Id))
        {
            throw new ArgumentException("The script reference belongs to another Explore source.", nameof(reference));
        }
        var cancellationToken = snapshot.CancellationToken;
        cancellationToken.ThrowIfCancellationRequested();
        var lease = lifetime.AcquireLease();
        ScriptContentInput? input = null;
        try
        {
            input = new ScriptContentInput(asset, lease);
            return new AssetContentReader(input.OpenReadAsync, input, reference, length, cancellationToken);
        }
        catch (Exception failure)
        {
            IAsyncDisposable retained = input is null ? lease : input;
            try
            {
                await retained.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception cleanupFailure)
            {
                failure.Data[RetirementKey] = retained;
                if (!ReferenceEquals(failure, cleanupFailure))
                {
                    failure.Data["ScriptContentReaderFactory.InputCleanupFailure"] = cleanupFailure;
                }
            }
            throw;
        }
    }

    /// <summary>Returns only the existing input retained by an unsuccessful factory cleanup, without retrying it.</summary>
    /// <param name="error">The original reader-construction failure.</param>
    /// <returns>The exact retryable input, or null when construction retained no unfinished dependency.</returns>
    internal static IAsyncDisposable? GetRetirement(Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.Data[RetirementKey] as IAsyncDisposable;
    }
}
