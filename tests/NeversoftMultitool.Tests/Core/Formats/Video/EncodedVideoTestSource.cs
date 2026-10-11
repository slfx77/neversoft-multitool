using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Records cursor acquisition while rejecting the whole-payload API and original-owner retirement.</summary>
/// <param name="cursor">The cursor transferred only when OpenRead succeeds.</param><param name="fileName">The original name.</param>
internal sealed class EncodedVideoTestSource(EncodedVideoTestCursor cursor, string fileName) : AssetSource, IDisposable
{
    /// <summary>The exact opening failure injected before ownership transfer.</summary>
    internal IOException? OpenFailure { get; init; }
    /// <summary>The count of original source openings.</summary>
    internal int Opens { get; private set; }
    /// <summary>The original source-opening token.</summary>
    internal CancellationToken OpenToken { get; private set; }
    /// <summary>The number of forbidden whole-payload reads.</summary>
    internal int ArrayReads { get; private set; }
    /// <summary>The number of original-owner disposals.</summary>
    internal int Disposals { get; private set; }
    /// <summary>The original archive occurrence, without a physical path.</summary>
    public override string DisplayName => "fixture.jar::" + fileName;
    /// <summary>The original source entry name.</summary>
    public override string EntryName => fileName;
    /// <summary>Rejects the old array route.</summary><returns>No bytes.</returns>
    /// <exception cref="InvalidOperationException">Always thrown if whole-payload transport regresses.</exception>
    public override byte[] ReadBytes() { ArrayReads++; throw new InvalidOperationException("Array transport is forbidden."); }
    /// <summary>Transfers the fixture cursor and records the original caller token.</summary>
    /// <param name="cancellationToken">The source-opening token.</param><returns>The independent owned cursor.</returns>
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Opens++;
        OpenToken = cancellationToken;
        if (OpenFailure is not null)
        {
            throw OpenFailure;
        }
        return cursor;
    }
    /// <summary>Reports no companions.</summary><param name="nameWithExtension">Unused name.</param><returns>False.</returns>
    public override bool CompanionExists(string nameWithExtension) => false;
    /// <summary>Returns no companion.</summary><param name="nameWithExtension">Unused name.</param><returns>Null.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;
    /// <summary>Returns no variant companion.</summary><param name="stem">Unused stem.</param>
    /// <param name="extensions">Unused suffixes.</param><param name="subdirs">Unused folders.</param><returns>Null.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions, IReadOnlyList<string>? subdirs = null) => null;
    /// <summary>Records disposal of the borrowed source owner, independently from its already-transferred cursor.</summary>
    public void Dispose() => Disposals++;
}
