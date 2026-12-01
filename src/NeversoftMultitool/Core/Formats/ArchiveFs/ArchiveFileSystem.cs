using Microsoft.Win32.SafeHandles;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Gba;
using NeversoftMultitool.Core.Formats.N64;
using NeversoftMultitool.Core.Formats.Nds;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.ArchiveFs;

/// <summary>
///     Factory for <see cref="IArchiveFileSystem" /> instances. Folds the
///     per-format detection and entry-listing dispatch that used to be
///     duplicated across the unpacker, CLI, probes, and tab backends.
/// </summary>
public static class ArchiveFileSystem
{
    /// <summary>
    ///     Nesting cap: WAD → PRE → PAK is the deepest real corpus shape; 4 is a
    ///     backstop against pathological self-referential containers.
    /// </summary>
    public const int MaxNestingDepth = 4;

    /// <summary>
    ///     Opens an on-disk archive, or returns null when the file is not a
    ///     supported/parseable archive (raw-data paks, WADs without .HED, …).
    /// </summary>
    public static IArchiveFileSystem? TryOpen(string path)
        => TryOpen(path, null);

    /// <summary>Retains one original primary handle for streaming archive metadata and all subsequent member reads.</summary>
    /// <param name="path">The existing physical archive path and display name.</param>
    /// <param name="openPrimary">Optional primary opener for the supported single-source stream readers; its returned handle is consumed.</param>
    /// <returns>The existing filesystem or null for an ordinary unsupported or malformed input.</returns>
    /// <remarks>Known failed-retirement markers propagate instead of becoming a null result and losing ownership.</remarks>
    internal static IArchiveFileSystem? TryOpen(string path, Func<string, SafeFileHandle>? openPrimary)
        => TryOpen(path, openPrimary, null);

    /// <summary>Captures the original primary and its exact ordered metadata or numeric companion inputs.</summary>
    /// <param name="path">The existing physical archive path and display name.</param>
    /// <param name="openPrimary">Optional primary opener; any returned handle is consumed.</param>
    /// <param name="openIndex">Optional WAD index or JAMDAT numeric chunk opener; returned streams remain owned through retirement.</param>
    /// <returns>The existing filesystem, or null for ordinary unsupported or malformed input.</returns>
    /// <remarks>Failed companion retirement remains a prerequisite of primary retirement.</remarks>
    internal static IArchiveFileSystem? TryOpen(string path, Func<string, SafeFileHandle>? openPrimary,
        Func<string, Stream>? openIndex)
        => TryOpen(path, openPrimary, openIndex, null);

    /// <summary>Captures physical archive inputs for metadata, member reads and deferred decoded-buffer reloads.</summary>
    /// <param name="path">The existing physical archive path and display name.</param>
    /// <param name="openPrimary">Optional primary opener; any returned handle is consumed.</param>
    /// <param name="openIndex">Optional WAD index or JAMDAT numeric chunk opener; returned streams remain owned through retirement.</param>
    /// <param name="openCompanion">Optional PAK companion opener; any returned handle is consumed.</param>
    /// <returns>The existing filesystem, or null for ordinary unsupported or malformed input.</returns>
    /// <remarks>Failed preparation and reload retirement remain prerequisites of captured input retirement.</remarks>
    internal static IArchiveFileSystem? TryOpen(string path, Func<string, SafeFileHandle>? openPrimary,
        Func<string, Stream>? openIndex, Func<string, SafeFileHandle>? openCompanion)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        // The cartridge carver handles its own content admission. Keep the same ROM bytes
        // for discovery and subsequent member reads, including when opened from a folder.
        if (Path.GetExtension(path).Equals(".gba", StringComparison.OrdinalIgnoreCase))
            return TryOpenGbaRom(path);

        var type = ArchiveTypeDetector.DetectAssetType(path);
        if (type == null)
        {
            return null;
        }

        if (type == ArchiveAssetType.N64)
        {
            return TryOpenN64Rom(path);
        }

        if (type == ArchiveAssetType.Wad)
        {
            try
            {
                return FileArchiveFileSystem.OpenWadWithListing(path, openPrimary, openIndex);
            }
            catch (Exception failure) when (IsUnmarkedPrimaryAdmissionFailure(failure))
            {
                return null;
            }
        }

        var listing = GetPrimaryListing(type.Value, path);
        if (listing is not null)
        {
            try
            {
                var filesystem = FileArchiveFileSystem.OpenWithListing(path, type.Value, listing, openPrimary);
                if (type == ArchiveAssetType.Pre && filesystem.Entries.Count == 0)
                {
                    DisposeRejectedPrimary(filesystem);
                    return null;
                }
                return filesystem;
            }
            catch (Exception failure) when (IsUnmarkedPrimaryAdmissionFailure(failure))
            {
                return null;
            }
        }

        // GOB entries are chunk CHAINS, not byte ranges — its own filesystem owns
        // both the .gob handle and the companion .gfc index.
        if (type == ArchiveAssetType.Gob)
        {
            return TryOpenGob(path);
        }

        if (type == ArchiveAssetType.Jar)
        {
            try
            {
                return JarArchiveFileSystem.Open(path);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException
                                           or NotSupportedException)
            {
                return null;
            }
        }

        if (type == ArchiveAssetType.Jamdat)
        {
            try
            {
                return FileArchiveFileSystem.OpenJamdatWithListing(path, openPrimary, openIndex);
            }
            catch (Exception failure) when (IsUnmarkedInputFailure(failure)
                && failure is InvalidDataException or IOException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        if (type == ArchiveAssetType.Pak)
        {
            try
            {
                return FileArchiveFileSystem.OpenPakWithListing(path, openPrimary, openCompanion);
            }
            catch (Exception failure) when (IsUnmarkedPrimaryAdmissionFailure(failure))
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>
    ///     Opens archive bytes with no disk container — synthetic buffers in
    ///     tests, or ad-hoc in-memory archives. The buffer is held strongly.
    /// </summary>
    public static IArchiveFileSystem? TryOpen(byte[] data, string entryName, string displayPath)
    {
        return TryOpenNested(data, entryName, displayPath, displayPath, 0, null,
            () => data, null, null);
    }

    /// <summary>Selects only existing single-primary stream readers, preserving each parser and original naming policy.</summary>
    /// <param name="type">The already detected archive interpretation.</param>
    /// <param name="path">The original naming path required only by CUT metadata.</param>
    /// <returns>The existing bounded listing adapter, or null for readers retaining their specialized source routes.</returns>
    private static Func<Stream, List<ArchiveEntry>>? GetPrimaryListing(ArchiveAssetType type, string path) => type switch
    {
        ArchiveAssetType.Pre => PreArchive.GetFileList,
        ArchiveAssetType.CompressedPre => CompressedPreArchive.GetFileList,
        ArchiveAssetType.Pkr => PkrArchive.GetFileList,
        ArchiveAssetType.Ddx => DdxArchive.GetFileList,
        ArchiveAssetType.Bon => BonArchive.GetFileList,
        ArchiveAssetType.Zip => QZipArchive.GetFileList,
        ArchiveAssetType.Cut => input => CutArchive.GetFileList(input, path),
        ArchiveAssetType.Nds => NdsRomArchive.GetFileList,
        ArchiveAssetType.Sdat => SdatArchive.GetFileList,
        ArchiveAssetType.J2meResource => J2MeResourceArchive.GetFileList,
        ArchiveAssetType.Zodiac => ZodiacArchive.GetFileList,
        ArchiveAssetType.Dtrz => DtrzArchive.GetFileList,
        _ => null
    };

    /// <summary>Closes an empty plain PRE before preserving its original null result.</summary>
    /// <param name="filesystem">The unpublished filesystem owning its original primary handle.</param>
    /// <remarks>Failed closure retains the filesystem behind any upstream prerequisites, without swallowing
    /// the original exception or adding a new retirement state machine.</remarks>
    private static void DisposeRejectedPrimary(FileArchiveFileSystem filesystem)
    {
        try
        {
            filesystem.Dispose();
        }
        catch (Exception failure)
        {
            var owner = new MediaInputOwner(new ExploreArchiveOwner(filesystem));
            var pending = AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystem.EmptyPreRetirement",
                [[StreamingMediaProcess.RetirementDataKey]], []);
            failure.Data[StreamingMediaProcess.RetirementDataKey] = pending is null
                ? owner : new MediaInputOwner(pending, owner);
            throw;
        }
    }

    /// <summary>Preserves ordinary stream-reader admission rejection while keeping failed input owners reachable.</summary>
    /// <param name="failure">The completed opener, metadata or primary-construction failure.</param>
    /// <returns>Whether the original parse/I/O rejection may safely become a null filesystem.</returns>
    private static bool IsUnmarkedPrimaryAdmissionFailure(Exception failure) =>
        IsUnmarkedInputFailure(failure)
        && failure is InvalidDataException or IOException or EndOfStreamException or ArgumentException or OverflowException;

    /// <summary>Rejects only failures without recognized input-retirement prerequisites.</summary>
    /// <param name="failure">The original completed opener, parsing or preparation failure.</param>
    /// <returns>True when ordinary admission rejection cannot lose a retained source owner.</returns>
    internal static bool IsUnmarkedInputFailure(Exception failure) =>
        AssetInputRetirement.GetRetirement(failure, "ArchiveFileSystem.NdsOpenRetirement",
            [[StreamingMediaProcess.RetirementDataKey]], []) is null;

    /// <summary>
    ///     Nested/in-memory open used by <see cref="ArchiveFileSystemBase.TryOpenNested(ArchiveEntry)" />.
    /// </summary>
    internal static IArchiveFileSystem? TryOpenNested(
        byte[] data, string entryName, string displayPath, string containerPath, int nestingDepth,
        IArchiveFileSystem? parent, Func<byte[]> reload, byte[]? companionData, Func<byte[]>? reloadCompanion)
    {
        var type = ArchiveTypeDetector.DetectNestedAssetType(entryName, data);
        if (type == null)
        {
            return null;
        }

        if (type == ArchiveAssetType.Jar)
        {
            try
            {
                return JarArchiveFileSystem.Open(data, displayPath, containerPath, nestingDepth, parent);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or ArgumentException
                                           or NotSupportedException)
            {
                return null;
            }
        }

        // A nested GOB is the .gob blob plus the sibling .gfc the parent supplied as
        // its companion; with no index there is nothing to enumerate.
        if (type == ArchiveAssetType.Gob)
        {
            if (companionData == null)
            {
                return null;
            }

            try
            {
                return GobArchiveFileSystem.Open(
                    data, companionData, displayPath, containerPath, nestingDepth, parent);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException)
            {
                return null;
            }
        }

        List<ArchiveEntry> entries;
        try
        {
            if (type == ArchiveAssetType.Pak)
            {
                return OpenNestedPak(data, entryName, displayPath, containerPath, nestingDepth,
                    parent, reload, companionData, reloadCompanion);
            }
            entries = type switch
            {
                ArchiveAssetType.Pre => PreArchive.GetFileList(data),
                ArchiveAssetType.CompressedPre => CompressedPreArchive.GetFileList(data),
                ArchiveAssetType.Pkr => PkrArchive.GetFileList(data),
                ArchiveAssetType.Sdat => SdatArchive.BuildFileList(data),
                ArchiveAssetType.J2meResource => J2MeResourceArchive.GetFileList(data),
                ArchiveAssetType.Zodiac => ZodiacArchive.GetFileList(data),
                ArchiveAssetType.Dtrz => DtrzArchive.GetFileList(data),
                _ => throw new InvalidOperationException()
            };
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or EndOfStreamException
                                       or ArgumentException or OverflowException)
        {
            return null;
        }

        if (entries.Count == 0)
        {
            return null;
        }

        return new BufferArchiveFileSystem(
            data, displayPath, containerPath, type.Value, nestingDepth, entries, parent,
            reload, companionData, reloadCompanion);
    }

    /// <summary>Shares decoded PAK coordinates between nested listing, members and weak-buffer reloads.</summary>
    /// <param name="data">The completely admitted encoded primary bytes, borrowed for preparation only.</param>
    /// <param name="entryName">The original primary name retaining platform suffix interpretation.</param>
    /// <param name="displayPath">The unchanged nested display identity.</param>
    /// <param name="containerPath">The original outer container path, never reopened here.</param>
    /// <param name="nestingDepth">The already admitted child nesting depth.</param>
    /// <param name="parent">The borrowed original filesystem, retained through use by its caller.</param>
    /// <param name="reload">Reloads encoded primary bytes from the exact original parent occurrence.</param>
    /// <param name="companionData">The selected encoded PAB or MPK bytes, or null when absent.</param>
    /// <param name="reloadCompanion">Reloads that exact encoded companion when its decoded buffer is collected.</param>
    /// <returns>A weak-buffer child using decoded coordinates, or null for the existing empty catalog gate.</returns>
    /// <remarks>Existing wrapper decoders retain complete encoded and decoded arrays. Temporary views borrow
    /// those bytes without taking the parent or its lease. Reload closures retain only original reload callbacks
    /// and the captured codec; they do not pin decoded arrays. Synchronous codecs retain their existing lack of
    /// token checks. Malformed wrapped companions now fail admission instead of exposing encoded member bytes.</remarks>
    private static BufferArchiveFileSystem? OpenNestedPak(byte[] data, string entryName, string displayPath,
        string containerPath, int nestingDepth, IArchiveFileSystem? parent, Func<byte[]> reload,
        byte[]? companionData, Func<byte[]>? reloadCompanion)
    {
        var (coordinates, codec) = PakArchive.DecodeWrapper(data, entryName);
        using var input = new BorrowedMemoryReadStream(coordinates);
        using var prepared = new PakArchivePreparation(input, entryName);
        prepared.Initialize();
        var entries = PakArchive.GetFileList(prepared, companionData is not null);
        if (entries.Count == 0)
        {
            return null;
        }
        var companion = companionData is null ? null : DecodeNestedPakCompanion(companionData, codec);
        Func<byte[]>? companionReload = reloadCompanion is null ? null
            : () => DecodeNestedPakCompanion(reloadCompanion(), codec);
        return new BufferArchiveFileSystem(coordinates, displayPath, containerPath,
            ArchiveAssetType.Pak, nestingDepth, entries, parent, () => ReloadNestedPak(reload, codec, entryName),
            companion, companionReload);
    }

    /// <summary>Recreates primary decoded coordinates without changing the captured wrapper interpretation.</summary>
    /// <param name="reload">The original parent-occurrence callback supplying encoded primary bytes.</param>
    /// <param name="codec">The codec captured when the original catalog was admitted.</param>
    /// <param name="entryName">The original primary member name supplying platform-specific entry flags.</param>
    /// <returns>The unchanged decoder's independently owned coordinate array.</returns>
    /// <exception cref="InvalidDataException">Reloaded bytes no longer use the catalog's wrapper interpretation.</exception>
    /// <remarks>Original callback failures and retirement markers propagate without normalization or cleanup.</remarks>
    private static byte[] ReloadNestedPak(Func<byte[]> reload, PakArchive.PakWrapperCodec codec, string entryName)
    {
        var (coordinates, currentCodec) = PakArchive.DecodeWrapper(reload(), entryName);
        if (currentCodec != codec)
        {
            throw new InvalidDataException("PAK reload no longer matches its captured wrapper interpretation.");
        }
        return coordinates;
    }

    /// <summary>Uses the existing primary-selected codec to restore the selected companion's decoded coordinates.</summary>
    /// <param name="encoded">The complete original companion bytes, borrowed by the existing view.</param>
    /// <param name="codec">The original primary wrapper interpretation; None preserves raw companion bytes.</param>
    /// <returns>The exact raw or decoded companion coordinate array.</returns>
    /// <remarks>No original parent or source is owned or reopened. Invalid wrapper data propagates through
    /// existing admission or reload failure policy; the existing LZSS whole-array fallback remains.</remarks>
    private static byte[] DecodeNestedPakCompanion(byte[] encoded, PakArchive.PakWrapperCodec codec)
    {
        using var companion = new PakArchiveData(encoded);
        return PakArchivePreparation.DecodeCompanion(companion, codec);
    }

    /// <summary>
    ///     .gob open: parse the companion .gfc index and keep a handle on the data
    ///     blob. Nothing is buffered — chunks are pulled per read.
    /// </summary>
    private static GobArchiveFileSystem? TryOpenGob(string path)
    {
        try
        {
            return GobArchiveFileSystem.Open(path);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or EndOfStreamException
                                       or ArgumentException or OverflowException)
        {
            return null;
        }
    }

    /// <summary>
    ///     .z64 open: carve the ROM's asset tree in memory (entries are
    ///     decompress+reassemble+carve products, not byte ranges — see
    ///     <see cref="CarvedArchiveFileSystem" />). ROMs without a master
    ///     directory (nothing in the corpus) return null; the extraction
    ///     paths keep their flat-scan fallback.
    /// </summary>
    private static CarvedArchiveFileSystem? TryOpenN64Rom(string path)
    {
        byte[] rom;
        try
        {
            rom = File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            return null;
        }

        if (!N64AssetCarver.TryCarve(rom, out var assets))
        {
            return null;
        }

        var entries = new List<ArchiveEntry>(assets.Count);
        var data = new List<byte[]>(assets.Count);
        foreach (var asset in assets)
        {
            var slash = asset.Path.LastIndexOf('/');
            entries.Add(new ArchiveEntry
            {
                Directory = slash > 0 ? asset.Path[..slash] : "",
                Name = slash > 0 ? asset.Path[(slash + 1)..] : asset.Path,
                Size = asset.Data.Length,
                Offset = data.Count
            });
            data.Add(asset.Data);
        }

        return new CarvedArchiveFileSystem(
            Path.GetFileName(path), path, ArchiveAssetType.N64, entries, data)
        {
            CartridgeHeader = rom.AsSpan(0, Math.Min(64, rom.Length)).ToArray()
        };
    }

    /// <summary>
    ///     Carves the original level and character records in memory alongside their ROM.
    /// </summary>
    private static CarvedArchiveFileSystem? TryOpenGbaRom(string path)
    {
        byte[] rom;
        try
        {
            rom = File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            return null;
        }

        var assets = GbaLevelCarver.Carve(rom);
        if (assets.Count == 0)
        {
            return null;
        }

        var entries = new List<ArchiveEntry>(assets.Count);
        var data = new List<byte[]>(assets.Count);
        foreach (var (assetPath, assetData) in assets)
        {
            var slash = assetPath.LastIndexOf('/');
            entries.Add(new ArchiveEntry
            {
                Directory = slash > 0 ? assetPath[..slash] : "",
                Name = slash > 0 ? assetPath[(slash + 1)..] : assetPath,
                Size = assetData.Length,
                Offset = data.Count
            });
            data.Add(assetData);
        }

        return new CarvedArchiveFileSystem(
            Path.GetFileName(path), path, ArchiveAssetType.Gba, entries, data);
    }
}
