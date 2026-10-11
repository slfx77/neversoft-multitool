using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Exposes one archive occurrence while rejecting array transport and retaining source ownership.</summary>
/// <param name="cursor">The independent cursor transferred only by a successful opening.</param>
/// <param name="entryName">The original archive-relative name used for suffix admission.</param>
internal sealed class ArchiveVideoAdmissionSource(ArchiveVideoAdmissionStream cursor, string entryName) : AssetSource
{
    /// <summary>Gets or initializes the exact failure thrown before a cursor transfers.</summary>
    internal IOException? OpenFailure { get; init; }

    /// <summary>Gets the number of admitted opening attempts.</summary>
    internal int Opens { get; private set; }

    /// <summary>Gets the token passed to the most recent opening.</summary>
    internal CancellationToken OpenToken { get; private set; }

    /// <summary>Gets the number of forbidden whole-payload reads.</summary>
    internal int ArrayReads { get; private set; }

    /// <summary>Gets the fixture's original archive occurrence.</summary>
    public override string DisplayName => "admission.wad::" + entryName;

    /// <summary>Gets the original entry name without a physical path.</summary>
    public override string EntryName => entryName;

    /// <summary>Rejects encoded array transport so tests exercise the new owning cursor route.</summary>
    /// <returns>No payload is returned.</returns>
    /// <exception cref="InvalidOperationException">Admission requests the whole-payload API.</exception>
    public override byte[] ReadBytes()
    {
        ArrayReads++;
        throw new InvalidOperationException("Video admission must open a cursor, not request an array.");
    }

    /// <summary>Transfers the fixture cursor with the original caller token after optional opening failure.</summary>
    /// <param name="cancellationToken">The admission token, checked before ownership transfers.</param>
    /// <returns>The independently disposable cursor, without transferring the original source owner.</returns>
    /// <exception cref="OperationCanceledException">The caller canceled before opening.</exception>
    /// <exception cref="IOException">The configured opening failure occurs.</exception>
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

    /// <summary>Reports that this occurrence has no companions.</summary>
    /// <param name="nameWithExtension">The unused companion name.</param>
    /// <returns>False.</returns>
    public override bool CompanionExists(string nameWithExtension) => false;

    /// <summary>Returns no companion for an exact name.</summary>
    /// <param name="nameWithExtension">The unused companion name.</param>
    /// <returns>Null.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;

    /// <summary>Returns no variant companion without performing discovery.</summary>
    /// <param name="stem">The unused stem.</param>
    /// <param name="extensions">The unused suffix choices.</param>
    /// <param name="subdirs">The unused directory choices.</param>
    /// <returns>Null.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => null;
}
