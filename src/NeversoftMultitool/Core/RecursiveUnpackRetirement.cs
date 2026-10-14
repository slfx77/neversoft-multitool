using NeversoftMultitool.Core.Formats;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core;

/// <summary>Retains a failed recursive archive's existing cleanup owner until an explicit drained retry.</summary>
/// <remarks>The caller serializes execution and retirement. A marked failure stops archive admission,
/// so one run retains only its current failed archive, not an accumulating queue of failed inputs.
/// Shared owns cleanup ordering, concurrent attempts and completed-stage accounting.</remarks>
internal sealed class RecursiveUnpackRetirement : IAsyncDisposable
{
    private static readonly IReadOnlyList<IReadOnlyList<string>> RetirementStages =
        [[StreamingMediaProcess.RetirementDataKey], ["SeekableInputSnapshot.InputRetirement"]];
    private MediaInputOwner? _owner;

    /// <summary>The original failure retained while its archive prerequisites remain unfinished.</summary>
    internal Exception? Failure { get; private set; }

    /// <summary>Whether another archive must wait for an explicit cleanup retry.</summary>
    internal bool HasPending => _owner is not null;

    /// <summary>Finds the existing cached projection without disposing or retrying any prerequisite.</summary>
    /// <param name="failure">The completed original archive failure.</param>
    /// <returns>The existing ordered owner, or null for an ordinary fully retired failure.</returns>
    internal static IAsyncDisposable? GetPending(Exception failure) => AssetInputRetirement.GetRetirement(
        failure, "RecursiveUnpacker.InputRetirement", RetirementStages, []);

    /// <summary>Captures one failed archive before presentation can reduce its exception to text.</summary>
    /// <param name="failure">The original exception with its completely published retirement markers.</param>
    /// <returns>Whether the failure requires admission to stop and its owner to remain reachable.</returns>
    internal bool Capture(Exception failure)
    {
        if (GetPending(failure) is not { } pending)
        {
            return false;
        }
        if (_owner is not null)
        {
            if (!ReferenceEquals(Failure, failure))
            {
                throw new InvalidOperationException("A recursive unpack owner must retire before another archive is admitted.");
            }
            return true;
        }
        _owner = new MediaInputOwner(pending);
        Failure = failure;
        return true;
    }

    /// <summary>Retries drained prerequisites without cancellation or synchronous cleanup on a UI context.</summary>
    /// <returns>A fresh attempt; failure preserves the exact owner and original diagnostic.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_owner is not { } owner)
        {
            return;
        }
        await Task.Run(async () => await owner.DisposeAsync().ConfigureAwait(false)).ConfigureAwait(false);
        _owner = null;
        Failure = null;
    }
}
