using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Video;

/// <summary>Detects accidental source reads or disposal while the existing loose-file conversion override is used.</summary>
internal sealed class VideoConversionTestSource : AssetSource, IDisposable
{
    private readonly string? _path;

    /// <summary>Creates a borrowed source with an optional filesystem identity and no readable media payload.</summary>
    /// <param name="path">The exact override path, or null for a legacy archive source.</param>
    internal VideoConversionTestSource(string? path) => _path = path;

    /// <summary>The exact loose path or a fixed archive occurrence label.</summary>
    public override string DisplayName => _path ?? "fixture.archive::nested/intro.bik";
    /// <summary>The fixture's unchanged leaf name.</summary>
    public override string EntryName => "intro.bik";
    /// <summary>The path borrowed by the existing conversion seam.</summary>
    public override string? FileSystemPath => _path;
    /// <summary>Number of forbidden data reads.</summary>
    internal int Reads { get; private set; }
    /// <summary>Number of owner disposal calls.</summary>
    internal int Disposals { get; private set; }

    /// <summary>Records and rejects media reads because these tests must not invoke decoders.</summary>
    /// <returns>No bytes.</returns>
    /// <exception cref="InvalidOperationException">A tested path attempted to read the synthetic source.</exception>
    public override byte[] ReadBytes()
    {
        Reads++;
        throw new InvalidOperationException("The conversion override must not read source bytes.");
    }

    /// <summary>Reports that this payload-free source has no companions.</summary>
    /// <param name="nameWithExtension">The unused companion name.</param><returns>False.</returns>
    public override bool CompanionExists(string nameWithExtension) => false;

    /// <summary>Returns no companion without accessing the filesystem.</summary>
    /// <param name="nameWithExtension">The unused companion name.</param><returns>Null.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension) => null;

    /// <summary>Returns no companion for any requested variant.</summary>
    /// <param name="stem">The unused stem.</param><param name="extensions">Unused candidate suffixes.</param>
    /// <param name="subdirs">Unused relative directories.</param><returns>Null.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => null;

    /// <summary>Records owner cleanup so the tests can detect premature adapter disposal.</summary>
    public void Dispose() => Disposals++;
}
