namespace NeversoftMultitool.Tests.Core.Formats.Archives;

/// <summary>Observes original stream retirement and can fail one release without closing the input.</summary>
/// <param name="bytes">The synthetic ZIP bytes owned by the retained input.</param>
/// <param name="failures">The number of releases to reject before closing the stream.</param>
internal sealed class RetainedZipRetirementStream(byte[] bytes, int failures = 0) : MemoryStream(bytes, writable: false)
{
    private int _failures = failures;

    /// <summary>The number of actual underlying retirement attempts.</summary>
    internal int ReleaseAttempts { get; private set; }

    /// <summary>The exact error retained by the failed final owner.</summary>
    internal IOException Failure { get; } = new("Retained ZIP input release failed.");

    /// <summary>Fails the configured attempts before closing the original stream.</summary>
    /// <param name="disposing">Whether owned managed resources are being released.</param>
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
        }
        base.Dispose(disposing);
    }
}
