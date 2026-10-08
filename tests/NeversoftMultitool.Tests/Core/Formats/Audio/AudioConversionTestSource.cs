using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Audio;

/// <summary>Observes exact source reads, companion identity and borrowed lifetime during common conversion.</summary>
/// <param name="name">The original entry name used for companion resolution.</param>
/// <param name="data">Bytes returned by an archive-style read.</param>
/// <param name="physicalPath">An optional physical path for testing stream-overload admission.</param>
internal sealed class AudioConversionTestSource(string name, byte[] data, string? physicalPath = null)
    : AssetSource, IDisposable
{
    internal int Reads { get; private set; }
    internal bool Disposed { get; private set; }
    internal List<string> CompanionNames { get; } = [];
    public override string DisplayName => "fixture.pre::audio/" + name;
    public override string EntryName => name;
    public override string? FileSystemPath => physicalPath;

    /// <summary>Records a payload read without changing or copying its contents.</summary>
    /// <returns>The originally supplied test payload.</returns>
    public override byte[] ReadBytes()
    {
        Reads++;
        return data;
    }

    /// <summary>Refuses broad existence probing; conversion must use its original exact companion namespace.</summary>
    /// <param name="nameWithExtension">The requested companion name.</param>
    /// <returns>Never returns; an unexpected probe fails the test.</returns>
    public override bool CompanionExists(string nameWithExtension) =>
        throw new InvalidOperationException("Unexpected companion existence probe: " + nameWithExtension);

    /// <summary>Records one exact companion request and reports that no companion is present.</summary>
    /// <param name="nameWithExtension">The original source-derived name.</param>
    /// <returns>Null, permitting tests to verify missing-companion results.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        CompanionNames.Add(nameWithExtension);
        return null;
    }

    /// <summary>Rejects extension/subdirectory expansion instead of hiding broadened lookup behavior.</summary>
    /// <param name="stem">The proposed companion stem.</param>
    /// <param name="extensions">Candidate extensions that should not be probed by these routes.</param>
    /// <param name="subdirs">Optional subdirectories that should not be probed.</param>
    /// <returns>Never returns; an unexpected expanded lookup fails the test.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new InvalidOperationException("Unexpected expanded companion lookup.");

    /// <summary>Records whether conversion incorrectly retires a source borrowed from its caller.</summary>
    public void Dispose() => Disposed = true;
}
