using System.Collections.ObjectModel;
using Slfx77.Multitool.Core.Operations;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>Registers portable archive extraction around the existing handlers without owning inputs or jobs.</summary>
internal static class ArchiveExtractionOperations
{
    /// <summary>Immutable format, executable identifier and display-key metadata for the declared archive routes.</summary>
    private static readonly ReadOnlyCollection<(ArchiveExtractionFormat Format, string Id, string NameKey)> _formats =
        Array.AsReadOnly<(ArchiveExtractionFormat Format, string Id, string NameKey)>(
        [
            (ArchiveExtractionFormat.Wad, "archive.extract.wad", "Archive.Extract.Wad"),
            (ArchiveExtractionFormat.Pkr, "archive.extract.pkr", "Archive.Extract.Pkr"),
            (ArchiveExtractionFormat.Ddx, "archive.extract.ddx", "Archive.Extract.Ddx"),
            (ArchiveExtractionFormat.Bon, "archive.extract.bon", "Archive.Extract.Bon"),
            (ArchiveExtractionFormat.CompressedPre, "archive.extract.compressed-pre", "Archive.Extract.CompressedPre"),
            (ArchiveExtractionFormat.Pre, "archive.extract.pre", "Archive.Extract.Pre"),
            (ArchiveExtractionFormat.Pak, "archive.extract.pak", "Archive.Extract.Pak"),
            (ArchiveExtractionFormat.Zip, "archive.extract.zip", "Archive.Extract.Zip"),
            (ArchiveExtractionFormat.Jar, "archive.extract.jar", "Archive.Extract.Jar"),
            (ArchiveExtractionFormat.J2meResource, "archive.extract.j2me-resource", "Archive.Extract.J2meResource"),
            (ArchiveExtractionFormat.Zodiac, "archive.extract.zodiac", "Archive.Extract.Zodiac"),
            (ArchiveExtractionFormat.Jamdat, "archive.extract.jamdat", "Archive.Extract.Jamdat"),
            (ArchiveExtractionFormat.Dtrz, "archive.extract.dtrz", "Archive.Extract.Dtrz"),
            (ArchiveExtractionFormat.Cut, "archive.extract.cut", "Archive.Extract.Cut"),
            (ArchiveExtractionFormat.Disc, "archive.extract.disc", "Archive.Extract.Disc"),
            (ArchiveExtractionFormat.N64, "archive.extract.n64", "Archive.Extract.N64"),
            (ArchiveExtractionFormat.Nds, "archive.extract.nds", "Archive.Extract.Nds"),
            (ArchiveExtractionFormat.Gob, "archive.extract.gob", "Archive.Extract.Gob"),
            (ArchiveExtractionFormat.Gba, "archive.extract.gba", "Archive.Extract.Gba")
        ]);

    /// <summary>Registers every declared archive route around one unchanged extractor without opening inputs.</summary>
    /// <param name="registry">The application capability registry composed before workflow execution.</param>
    /// <exception cref="ArgumentNullException">The registry is null.</exception>
    /// <exception cref="ArgumentException">A declared operation identifier is already registered.</exception>
    /// <remarks>WAD requires its HED indexes and GOB requires its GFC index. PAK data may be resident or require
    /// its selected PAB or MPK companion. Disc images may reference separate track files; retail Wii DATA
    /// partitions require the existing user-provisioned common key. Those source-specific conditions remain
    /// enforced by the original readers. PAK and disc families have no universal external dependency to list.</remarks>
    internal static void Register(CapabilityRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var operation = new ArchiveExtractionOperation();
        foreach (var format in _formats)
        {
            RegisterFormat(registry, format, operation);
        }
    }

    /// <summary>Executes the matching archive registration, retaining the original dispatcher's unknown-format behavior.</summary>
    /// <param name="request">The unchanged captured route, naming path, destination, progress and optional borrowed lease.</param>
    /// <param name="cancellationToken">The original extraction token forwarded without replacement.</param>
    /// <returns>The original extractor's processed-entry count after its callbacks complete.</returns>
    /// <exception cref="ArgumentNullException">The request is null.</exception>
    /// <exception cref="OperationCanceledException">The original extraction token is canceled.</exception>
    /// <remarks>Call from the existing CLI or background-worker boundary, never the UI thread. Only the matching
    /// registration is constructed per item. Source-specific companion and key admission remains in the original
    /// reader, and unknown formats retain the original dispatcher. The caller owns any retained lease until
    /// extraction and callbacks finish.</remarks>
    internal static ArchiveExtractionResult Execute(ArchiveExtractionRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var format in _formats)
        {
            if (request.Format != format.Format)
            {
                continue;
            }
            var registry = new CapabilityRegistry();
            RegisterFormat(registry, format, new ArchiveExtractionOperation());
            return registry.ExecuteAsync<ArchiveExtractionRequest, ArchiveExtractionResult>(format.Id, request,
                cancellationToken).GetAwaiter().GetResult();
        }
        return ArchiveExtractionOperation.Execute(request, cancellationToken);
    }

    /// <summary>Uses the same declaration and format guard for application composition and individual worker dispatch.</summary>
    /// <param name="registry">The application or single-item capability registry.</param>
    /// <param name="format">The private immutable route, executable identifier and localized display key.</param>
    /// <param name="operation">The unchanged extractor shared by the composed registrations.</param>
    /// <remarks>Dependencies describe invariant companion requirements, not current availability or source discovery.</remarks>
    private static void RegisterFormat(CapabilityRegistry registry,
        (ArchiveExtractionFormat Format, string Id, string NameKey) format, ArchiveExtractionOperation operation)
    {
        registry.Register<ArchiveExtractionRequest, ArchiveExtractionResult>(
            new OperationCapability(format.Id, format.NameKey, ["archive"], ["windows", "linux", "macos"],
                format.Format switch
                {
                    ArchiveExtractionFormat.Wad => ["hed-companion"],
                    ArchiveExtractionFormat.Gob => ["gfc-companion"],
                    _ => []
                }),
            new ArchiveFormatExtractionOperation(format.Format, operation));
    }
}
