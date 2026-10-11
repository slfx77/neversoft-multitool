using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Borrows one carved character and its original ROM without copying either to disk.</summary>
/// <param name="record">The original character record carved from the retained ROM.</param>
/// <param name="rom">The exact bounded game fixture used by the existing GBA tests.</param>
internal sealed class GbaClipExportTestSource(byte[] record, byte[] rom) : AssetSource, IDisposable
{
    /// <summary>Gets how often the operation reads the original character.</summary>
    internal int PrimaryReads { get; private set; }

    /// <summary>Gets how often the operation reads the exact ROM companion.</summary>
    internal int CompanionReads { get; private set; }

    /// <summary>Gets whether the caller has retired this borrowed source.</summary>
    internal bool Disposed { get; private set; }

    /// <inheritdoc />
    public override string DisplayName => "original.gba::13_character.chr.gba";

    /// <inheritdoc />
    public override string EntryName => "13_character.chr.gba";

    /// <summary>Returns the carved source record while recording access before cancellation assertions.</summary>
    /// <returns>The original character bytes, without a replacement array.</returns>
    public override byte[] ReadBytes()
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        PrimaryReads++;
        return record;
    }

    /// <summary>Returns only the parser's original exact-name ROM companion.</summary>
    /// <param name="nameWithExtension">The original companion basename.</param>
    /// <returns>The retained ROM bytes.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        Assert.Equal(GbaLevelCarver.RomEntryName, nameWithExtension);
        CompanionReads++;
        return rom;
    }

    /// <summary>Rejects lookup-policy changes outside the exact original ROM companion request.</summary>
    /// <param name="stem">Unexpected candidate stem.</param>
    /// <param name="extensions">Unexpected suffix candidates.</param>
    /// <param name="subdirs">Unexpected search directories.</param>
    /// <returns>Never returns a payload.</returns>
    /// <exception cref="NotSupportedException">An alternate companion search was attempted.</exception>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new NotSupportedException("Unexpected GBA companion search.");

    /// <summary>Rejects an existence-only lookup that cannot substitute for the required ROM bytes.</summary>
    /// <param name="nameWithExtension">Unexpected companion basename.</param>
    /// <returns>Never returns an existence result.</returns>
    /// <exception cref="NotSupportedException">A companion existence probe was attempted.</exception>
    public override bool CompanionExists(string nameWithExtension) =>
        throw new NotSupportedException("Unexpected GBA companion existence probe.");

    /// <summary>Records caller retirement without disposing any parser document or output.</summary>
    public void Dispose() => Disposed = true;
}
