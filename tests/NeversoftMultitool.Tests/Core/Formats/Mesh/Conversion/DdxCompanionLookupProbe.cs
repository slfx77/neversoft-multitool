using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Observes existing companion APIs without introducing a production stream or allocation test seam.</summary>
internal sealed class DdxCompanionLookupProbe : AssetSource
{
    /// <summary>The real resolved companion path, or null for the archive-style byte fallback.</summary>
    internal string? ResolvedPath { get; init; }
    /// <summary>The original companion bytes for the compatibility and fingerprint routes.</summary>
    internal byte[]? CompanionBytes { get; set; }
    /// <summary>Whether requesting a complete companion array is forbidden for this path-capable source.</summary>
    internal bool RejectByteReads { get; init; }
    /// <summary>The exact ordered path requests made by the resolver.</summary>
    internal List<string> PathRequests { get; } = [];
    /// <summary>The exact ordered full-array requests made by the resolver or identity observer.</summary>
    internal List<string> ByteRequests { get; } = [];
    /// <inheritdoc />
    public override string DisplayName => "fixture.ddm";
    /// <inheritdoc />
    public override string EntryName => "fixture.ddm";

    /// <summary>Supplies a stable primary for the existing thumbnail read-transcript contract.</summary>
    /// <returns>A small independently owned primary payload.</returns>
    public override byte[] ReadBytes() => [1];

    /// <summary>Returns the declared real companion path and records the exact existing lookup API.</summary>
    /// <param name="nameWithExtension">The DDX basename requested by the resolver.</param>
    /// <returns>The configured real path, or null for byte-only sources.</returns>
    public override string? TryResolveCompanionPath(string nameWithExtension)
    {
        PathRequests.Add(nameWithExtension);
        return ResolvedPath;
    }

    /// <summary>Records full-container requests and can reject them for a source that supplies a real path.</summary>
    /// <param name="nameWithExtension">The original DDX basename.</param>
    /// <returns>The configured original array, or null when missing.</returns>
    /// <exception cref="InvalidOperationException">A full-container read bypassed the available file path.</exception>
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        ByteRequests.Add(nameWithExtension);
        if (RejectByteReads)
        {
            throw new InvalidOperationException("A path-capable DDX source must not materialize its full companion.");
        }
        return CompanionBytes;
    }

    /// <summary>Rejects unrelated alternate companion searches outside this narrow DDX contract.</summary>
    /// <param name="stem">An unexpected alternate stem.</param>
    /// <param name="extensions">Unexpected suffix candidates.</param>
    /// <param name="subdirs">Unexpected directory candidates.</param>
    /// <returns>No payload; the unexpected route fails immediately.</returns>
    /// <exception cref="NotSupportedException">The resolver made an unsupported alternate lookup.</exception>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new NotSupportedException();

    /// <summary>Rejects existence-only queries so path and byte ownership decisions remain directly observable.</summary>
    /// <param name="nameWithExtension">An unexpected existence query.</param>
    /// <returns>No verdict; the unexpected route fails immediately.</returns>
    /// <exception cref="NotSupportedException">The resolver made an unsupported existence query.</exception>
    public override bool CompanionExists(string nameWithExtension) => throw new NotSupportedException();
}
