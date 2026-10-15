// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Texture;

/// <summary>Supplies bounded texture bytes or an exact injected read failure while recording borrowed-source access.</summary>
/// <param name="name">The original source entry name.</param>
/// <param name="read">Returns the original payload or throws the original controlled failure.</param>
internal sealed class TextureBatchExtractionTestSource(string name, Func<byte[]> read) : AssetSource, IDisposable
{
    private int _reads;
    private int _disposals;

    /// <summary>Gets the number of actual payload requests.</summary>
    internal int Reads => Volatile.Read(ref _reads);

    /// <summary>Gets whether a caller has explicitly retired this borrowed source.</summary>
    internal bool Disposed => Volatile.Read(ref _disposals) != 0;

    /// <summary>Gets an archive-style identity independent of the planned output path.</summary>
    public override string DisplayName => "fixture.wad::" + name;

    /// <summary>Gets the original decoding name without creating a physical-path fallback.</summary>
    public override string EntryName => name;

    /// <summary>Records a payload read and invokes the supplied original reader without wrapping its failures.</summary>
    /// <returns>The originally supplied texture bytes.</returns>
    public override byte[] ReadBytes()
    {
        Interlocked.Increment(ref _reads);
        return read();
    }

    /// <summary>Rejects companion discovery for the self-contained PNG and NGC fixtures.</summary>
    /// <param name="nameWithExtension">The unexpected companion candidate.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="InvalidOperationException">The tested route unexpectedly probes a companion.</exception>
    public override bool CompanionExists(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected texture companion probe: " + nameWithExtension);

    /// <summary>Rejects exact-name companion reads for self-contained fixtures.</summary>
    /// <param name="nameWithExtension">The unexpected companion candidate.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="InvalidOperationException">The tested route unexpectedly reads a companion.</exception>
    public override byte[]? TryReadCompanion(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected texture companion read: " + nameWithExtension);

    /// <summary>Rejects expanded companion searches for self-contained fixtures.</summary>
    /// <param name="stem">The unexpected companion stem.</param>
    /// <param name="extensions">The unused proposed suffixes.</param>
    /// <param name="subdirs">The unused proposed subdirectories.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="InvalidOperationException">The tested route unexpectedly searches companions.</exception>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) =>
        throw new InvalidOperationException("Unexpected texture companion search: " + stem);

    /// <summary>Records explicit caller cleanup independently of any decoder's payload reads.</summary>
    public void Dispose() => Interlocked.Increment(ref _disposals);
}
