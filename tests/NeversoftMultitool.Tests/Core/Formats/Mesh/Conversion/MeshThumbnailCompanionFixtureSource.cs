using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Joins the existing real DDM primary fixture to an exact companion cursor supplied by a real resolver or observed stream.</summary>
/// <param name="open">Original source resolver or deterministic read-fault seam, without another discovery policy.</param>
internal sealed class MeshThumbnailCompanionFixtureSource(
    Func<string, long, CancellationToken, Stream?> open) : AssetSource
{
    /// <summary>The independently authored DDM triangle used by both array and cursor preparations.</summary>
    internal byte[] Primary { get; } = DdxOrdinaryCompanionFixture.CreateDdm();
    /// <summary>The number of actual companion opening admissions.</summary>
    internal int OpenCalls { get; private set; }
    /// <summary>The exact extent ceiling delivered to the underlying resolver before backend reads.</summary>
    internal long LastMaximumBytes { get; private set; }
    /// <inheritdoc />
    public override string DisplayName => "sample.ddm";
    /// <inheritdoc />
    public override string EntryName => "sample.ddm";
    /// <summary>Returns the existing small real DDM fixture without opening another source.</summary>
    /// <returns>The same independently authored primary bytes.</returns>
    public override byte[] ReadBytes() => Primary;

    /// <summary>Forwards exact companion admission while recording its predecode extent ceiling.</summary>
    /// <param name="nameWithExtension">The original exact requested basename.</param>
    /// <param name="maximumBytes">The observer's original extent ceiling.</param>
    /// <param name="cancellationToken">The original capture token.</param>
    /// <returns>The exact resolver's caller-owned cursor or absent result.</returns>
    public override Stream? TryOpenCompanion(string nameWithExtension, long maximumBytes,
        CancellationToken cancellationToken = default)
    {
        OpenCalls++;
        LastMaximumBytes = maximumBytes;
        return open(nameWithExtension, maximumBytes, cancellationToken);
    }

    /// <summary>Allows ordinary absent lighting and PSX texture state but rejects whole-container DDX fallback.</summary>
    /// <param name="nameWithExtension">The ordinary DDM parser's companion name.</param>
    /// <returns>Null for absent LIT or PSX (c451c0aa); requesting DDX through an array fails the test.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension) => nameWithExtension is "sample.lit" or "sample.psx"
        ? null : throw new InvalidOperationException("Thumbnail preparation materialized the DDX container.");

    /// <summary>Rejects alternate lookup because these tests exercise the original exact-name DDX route.</summary>
    /// <param name="stem">Unexpected search stem.</param><param name="extensions">Unexpected ordered suffixes.</param>
    /// <param name="subdirs">Unexpected directories.</param><returns>No result.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new NotSupportedException();

    /// <summary>Rejects existence-only queries outside the actual ordinary DDM read contract.</summary>
    /// <param name="nameWithExtension">Unexpected companion name.</param><returns>No result.</returns>
    public override bool CompanionExists(string nameWithExtension) => throw new NotSupportedException();
}
