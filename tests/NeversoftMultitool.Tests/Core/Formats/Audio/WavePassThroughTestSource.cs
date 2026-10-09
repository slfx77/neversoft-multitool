using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Observes streamed WAVE source access and caller ownership while rejecting materialization and companion lookups.</summary>
/// <param name="name">The exact original entry name used by the conversion route.</param>
/// <param name="open">Creates the independently owned stream for each admitted request.</param>
/// <param name="physicalPath">An optional original physical path for in-place and path-based admission tests.</param>
internal sealed class WavePassThroughTestSource(string name, Func<Stream> open, string? physicalPath = null)
    : AssetSource, IDisposable
{
    /// <summary>Gets how many non-canceled stream openings reached the supplied delegate.</summary>
    internal int Opens { get; private set; }

    /// <summary>Gets how many forbidden whole-payload reads were attempted.</summary>
    internal int Reads { get; private set; }

    /// <summary>Gets whether a caller explicitly disposed the source object, independently of its streams.</summary>
    internal bool Disposed { get; private set; }

    /// <summary>Gets the stable archive-style identity of this original source.</summary>
    public override string DisplayName => "fixture.pre::audio/" + name;

    /// <summary>Gets the exact supplied entry name and extension.</summary>
    public override string EntryName => name;

    /// <summary>Gets the optional supplied original path without probing or reopening it.</summary>
    public override string? FileSystemPath => physicalPath;

    /// <summary>Records and rejects a whole-payload fallback instead of silently permitting materialization.</summary>
    /// <returns>Never returns; this fixture admits only independent stream reads.</returns>
    /// <exception cref="InvalidOperationException">A conversion attempted the forbidden byte-array path.</exception>
    public override byte[] ReadBytes()
    {
        Reads++;
        throw new InvalidOperationException("WAVE pass-through must not materialize the original source through ReadBytes.");
    }

    /// <summary>Checks cancellation before counting and opening the exact request-owned stream.</summary>
    /// <param name="cancellationToken">Prevents cursor creation when the request is already canceled.</param>
    /// <returns>The exact stream supplied by the test delegate, to be disposed by the request owner.</returns>
    /// <exception cref="OperationCanceledException">The request was canceled before opening.</exception>
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Opens++;
        return open();
    }

    /// <summary>Rejects unexpected companion existence probing for a self-contained WAVE source.</summary>
    /// <param name="nameWithExtension">The unexpected requested name.</param>
    /// <returns>Never returns; any companion access is a test failure.</returns>
    /// <exception cref="InvalidOperationException">A companion existence probe was attempted.</exception>
    public override bool CompanionExists(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected WAVE companion existence probe: " + nameWithExtension);

    /// <summary>Rejects unexpected exact-name companion reads.</summary>
    /// <param name="nameWithExtension">The unexpected requested name.</param>
    /// <returns>Never returns; any companion access is a test failure.</returns>
    /// <exception cref="InvalidOperationException">A companion payload read was attempted.</exception>
    public override byte[]? TryReadCompanion(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected WAVE companion read: " + nameWithExtension);

    /// <summary>Rejects unexpected extension or subdirectory companion searches.</summary>
    /// <param name="stem">The unexpected requested stem.</param>
    /// <param name="extensions">Candidate extensions that must not be searched.</param>
    /// <param name="subdirs">Candidate subdirectories that must not be searched.</param>
    /// <returns>Never returns; any companion access is a test failure.</returns>
    /// <exception cref="InvalidOperationException">An expanded companion read was attempted.</exception>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new InvalidOperationException("Unexpected expanded WAVE companion read.");

    /// <summary>Rejects unexpected exact-name companion path resolution.</summary>
    /// <param name="nameWithExtension">The unexpected requested name.</param>
    /// <returns>Never returns; any companion access is a test failure.</returns>
    /// <exception cref="InvalidOperationException">A companion path lookup was attempted.</exception>
    public override string? TryResolveCompanionPath(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected WAVE companion path lookup: " + nameWithExtension);

    /// <summary>Rejects unexpected extension or subdirectory companion path resolution.</summary>
    /// <param name="stem">The unexpected requested stem.</param>
    /// <param name="extensions">Candidate extensions that must not be searched.</param>
    /// <param name="subdirs">Candidate subdirectories that must not be searched.</param>
    /// <returns>Never returns; any companion access is a test failure.</returns>
    /// <exception cref="InvalidOperationException">An expanded companion path lookup was attempted.</exception>
    public override string? TryResolveCompanionPath(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new InvalidOperationException("Unexpected expanded WAVE companion path lookup.");

    /// <summary>Records explicit source retirement without closing any independently owned request stream.</summary>
    public void Dispose() => Disposed = true;
}
