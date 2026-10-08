using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Provides an observed cursor while refusing any whole-payload compatibility read.</summary>
internal sealed class AudioPlaybackTestSource(AudioPlaybackTestStream stream) : AssetSource
{
    internal int OpenCount { get; private set; }
    public override string DisplayName => "test-archive::duplicate.wav";
    public override string EntryName => "duplicate.wav";

    /// <summary>Fails if playback preparation falls back to a materialized byte array.</summary>
    public override byte[] ReadBytes() => throw new InvalidOperationException("Whole-payload reads are forbidden.");

    /// <summary>Transfers only the observed cursor, retaining the original source object.</summary>
    /// <param name="cancellationToken">Cancels before cursor admission.</param>
    /// <returns>The exact independent cursor supplied to this fixture.</returns>
    public override Stream OpenRead(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        OpenCount++;
        return stream;
    }

    /// <summary>Reports that this encoded stream has no companions.</summary>
    public override bool CompanionExists(string nameWithExtension) => false;

    /// <summary>Returns no companion payload.</summary>
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;

    /// <summary>Returns no companion payload for extension-based lookup.</summary>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => null;
}
