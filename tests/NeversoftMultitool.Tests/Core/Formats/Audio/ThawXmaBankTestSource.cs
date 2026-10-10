using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Observes bank cursor ownership and exact original companion reads while forbidding payload materialization.</summary>
/// <param name="open">Creates the independently owned WAD cursor.</param>
/// <param name="companion">Resolves only an explicitly requested original DAT name.</param>
/// <param name="physicalPath">An optional path used to prove prepared-payload precedence.</param>
internal sealed class ThawXmaBankTestSource(Func<Stream> open, Func<string, byte[]?> companion,
    string? physicalPath = null) : AssetSource, IDisposable
{
    /// <summary>Gets how many non-canceled cursor openings were attempted.</summary>
    internal int Opens { get; private set; }
    /// <summary>Gets how many forbidden whole-bank reads were attempted.</summary>
    internal int Reads { get; private set; }
    /// <summary>Gets the exact requested companion basenames in order.</summary>
    internal List<string> CompanionReads { get; } = [];
    /// <summary>Gets whether the caller-owned source was retired.</summary>
    internal bool Disposed { get; private set; }
    /// <inheritdoc />
    public override string DisplayName => "fixture.pre::audio/" + EntryName;
    /// <inheritdoc />
    public override string EntryName => "unrelated-entry.wad";
    /// <inheritdoc />
    public override string? FileSystemPath => physicalPath;

    /// <inheritdoc />
    public override byte[] ReadBytes()
    {
        Reads++;
        throw new InvalidOperationException("The THAW source route must not materialize the WAD.");
    }

    /// <inheritdoc />
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Opens++;
        return open();
    }

    /// <inheritdoc />
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        CompanionReads.Add(nameWithExtension);
        return companion(nameWithExtension);
    }

    /// <inheritdoc />
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) =>
        throw new InvalidOperationException("Unexpected expanded companion lookup.");
    /// <inheritdoc />
    public override bool CompanionExists(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected companion existence probe: " + nameWithExtension);
    /// <inheritdoc />
    public override string? TryResolveCompanionPath(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected companion path lookup: " + nameWithExtension);
    /// <inheritdoc />
    public override string? TryResolveCompanionPath(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) =>
        throw new InvalidOperationException("Unexpected expanded companion path lookup.");
    /// <summary>Records explicit source retirement independently of any opened cursor.</summary>
    public void Dispose() => Disposed = true;
}
