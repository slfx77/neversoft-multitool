using NeversoftMultitool.Core.Formats;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Records actual thumbnail parser reads and permits content replacement without changing source identity.</summary>
internal sealed class MeshThumbnailIdentityFixtureSource : AssetSource
{
    internal byte[] Primary { get; set; } = [1];
    internal byte[]? Ddx { get; set; }
    internal byte[]? Lit { get; set; }
    internal byte[]? Psx { get; set; }
    internal List<string> Reads { get; } = [];
    public override string DisplayName => "sample.ddm";
    public override string EntryName => "sample.ddm";

    /// <summary>Returns the exact primary array and records every request.</summary>
    /// <returns>The current primary payload.</returns>
    public override byte[] ReadBytes()
    {
        Reads.Add("primary");
        return Primary;
    }

    /// <summary>Returns the original companion array through the exact-name DDM lookup route.</summary>
    /// <param name="nameWithExtension">Expected DDX, LIT or PSX basename.</param>
    /// <returns>The current companion array, or null when missing.</returns>
    public override byte[]? TryReadCompanion(string nameWithExtension)
    {
        Reads.Add(nameWithExtension);
        return nameWithExtension switch
        {
            "sample.ddx" => Ddx,
            "sample.lit" => Lit,
            "sample.psx" => Psx,
            _ => throw new InvalidOperationException("Unexpected thumbnail companion lookup.")
        };
    }

    /// <summary>Rejects alternate searches, so production DDM parser drift cannot bypass identity assertions.</summary>
    /// <param name="stem">Unexpected stem.</param>
    /// <param name="extensions">Unexpected suffixes.</param>
    /// <param name="subdirs">Unexpected directory search.</param>
    /// <returns>No payload.</returns>
    public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
        IReadOnlyList<string>? subdirs = null) => throw new NotSupportedException();

    /// <summary>Rejects unexpected source paths outside the thumbnail's observed read contract.</summary>
    /// <param name="nameWithExtension">Unexpected lookup.</param>
    /// <returns>No result.</returns>
    public override bool CompanionExists(string nameWithExtension) => throw new NotSupportedException();
}
