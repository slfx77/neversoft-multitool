using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core;

/// <summary>Exercises the real archive base disposal contract with observable, optionally failing cleanup.</summary>
internal sealed class ArchiveRetirementTestFileSystem : ArchiveFileSystemBase
{
    private int _attempts;
    private int _successfulDisposals;
    private int _activeAttempts;
    private int _maximumConcurrentAttempts;
    private volatile bool _closed;

    /// <summary>Creates one in-memory entry with an optional first-attempt cleanup failure.</summary>
    /// <param name="failFirstAttempt">Whether the first cleanup attempt throws its retained exception.</param>
    internal ArchiveRetirementTestFileSystem(bool failFirstAttempt = false)
        : base("retirement.wad", Path.Combine(Path.GetTempPath(), "retirement.wad"), ArchiveAssetType.Wad,
            0, [new ArchiveEntry { Name = "movie.sfd", Size = 1 }], null)
    {
        Failure = failFirstAttempt ? new IOException("Injected archive cleanup failure.") : null;
    }

    /// <summary>The exception thrown only by the first cleanup attempt, when requested.</summary>
    internal IOException? Failure { get; }

    /// <summary>Runs inside the protected cleanup hook to control overlap or synchronous reentry.</summary>
    internal Action? OnDisposing { get; set; }

    /// <summary>The number of actual protected cleanup calls.</summary>
    internal int Attempts => Volatile.Read(ref _attempts);

    /// <summary>The number of protected cleanup calls that completed successfully.</summary>
    internal int SuccessfulDisposals => Volatile.Read(ref _successfulDisposals);

    /// <summary>The largest number of simultaneously active protected cleanup calls.</summary>
    internal int MaximumConcurrentAttempts => Volatile.Read(ref _maximumConcurrentAttempts);

    /// <inheritdoc />
    public override byte[] ReadEntry(ArchiveEntry entry)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (!ReferenceEquals(entry, Entries[0]))
        {
            throw new ArgumentException("The entry belongs to another archive.", nameof(entry));
        }

        return [7];
    }

    /// <summary>Closes reads immediately while allowing failed resource cleanup to be retried.</summary>
    /// <param name="disposing">Whether managed resources should be released.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _closed = true;
            var attempt = Interlocked.Increment(ref _attempts);
            var active = Interlocked.Increment(ref _activeAttempts);
            Interlocked.Exchange(ref _maximumConcurrentAttempts, Math.Max(active, MaximumConcurrentAttempts));
            try
            {
                OnDisposing?.Invoke();
                if (attempt == 1 && Failure is not null)
                {
                    throw Failure;
                }

                Interlocked.Increment(ref _successfulDisposals);
            }
            finally
            {
                Interlocked.Decrement(ref _activeAttempts);
            }
        }

        base.Dispose(disposing);
    }
}
