using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Exposes the exact late-platform occurrence while rejecting whole-payload and companion access.</summary>
/// <param name="name">The original compound filename.</param>
/// <param name="open">Returns the independently owned cursor for an admitted request.</param>
internal sealed class LatePlatformAudioTestSource(string name, Func<Stream> open) : AssetSource, IDisposable
{
    /// <summary>Gets admitted cursor openings.</summary>
    internal int Opens { get; private set; }

    /// <summary>Gets attempted whole-payload reads, which always fail.</summary>
    internal int Reads { get; private set; }

    /// <summary>Gets whether the caller retired the source independently of its cursor.</summary>
    internal bool Disposed { get; private set; }

    /// <summary>Gets an archive-style identity retaining the original entry name.</summary>
    public override string DisplayName => "fixture.pre::audio/" + name;

    /// <summary>Gets the exact original compound filename.</summary>
    public override string EntryName => name;

    /// <summary>Rejects materialization so a bounded-metadata test cannot pass through the old byte fallback.</summary>
    /// <returns>Never returns.</returns>
    /// <exception cref="InvalidOperationException">Whole-payload reading was attempted.</exception>
    public override byte[] ReadBytes()
    {
        Reads++;
        throw new InvalidOperationException("Late-platform metadata must not materialize the source.");
    }

    /// <summary>Opens the exact cursor only after checking the original cancellation token.</summary>
    /// <param name="cancellationToken">The requesting probe lifetime.</param>
    /// <returns>The cursor owned by the requesting probe.</returns>
    /// <exception cref="OperationCanceledException">The probe was canceled before opening.</exception>
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Opens++;
        return open();
    }

    /// <summary>Rejects companion probing for a self-contained late-platform payload.</summary>
    /// <param name="nameWithExtension">The unexpected companion name.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="InvalidOperationException">A companion lookup was attempted.</exception>
    public override bool CompanionExists(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected companion lookup: " + nameWithExtension);

    /// <summary>Rejects exact-name companion reading.</summary>
    /// <param name="nameWithExtension">The unexpected companion name.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="InvalidOperationException">A companion read was attempted.</exception>
    public override byte[]? TryReadCompanion(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected companion read: " + nameWithExtension);

    /// <summary>Rejects companion searches across extensions or subdirectories.</summary>
    /// <param name="stem">The unexpected companion stem.</param>
    /// <param name="extensions">The unexpected extension candidates.</param>
    /// <param name="subdirs">The unexpected directory candidates.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="InvalidOperationException">A companion search was attempted.</exception>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new InvalidOperationException("Unexpected companion search.");

    /// <summary>Records source retirement without closing an independently owned cursor.</summary>
    public void Dispose() => Disposed = true;
}
