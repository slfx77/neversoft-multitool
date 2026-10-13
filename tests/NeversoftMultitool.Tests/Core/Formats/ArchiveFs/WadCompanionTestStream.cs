namespace NeversoftMultitool.Tests.Core.Formats.ArchiveFs;

/// <summary>Observes retirement of a small captured HED and rejects configured attempts without closing it.</summary>
/// <param name="bytes">The independently authored companion table.</param>
/// <param name="failures">The retirement attempts to reject before closing the same stream.</param>
internal sealed class WadCompanionTestStream(byte[] bytes, int failures = 0) : MemoryStream(bytes, writable: false)
{
    private int _failures = failures;

    /// <summary>The number of underlying close attempts, including failed attempts.</summary>
    internal int ReleaseAttempts { get; private set; }

    /// <summary>Whether the original input has completed retirement.</summary>
    internal bool Closed { get; private set; }

    /// <summary>The exact exception used by every configured failed close.</summary>
    internal IOException Failure { get; } = new("Captured WAD index retirement failed.");

    /// <summary>Preserves the original stream when a close fails so its owner can retry it.</summary>
    /// <param name="disposing">Whether managed input resources are being released.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            ReleaseAttempts++;
            if (_failures > 0)
            {
                _failures--;
                throw Failure;
            }
            Closed = true;
        }
        base.Dispose(disposing);
    }
}
