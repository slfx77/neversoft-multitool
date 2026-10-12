using JetBrains.Annotations;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Runtime.ExceptionServices;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Qb;
using Slfx77.Multitool.Core.IO;
using Slfx77.Multitool.Core.Media;
using Slfx77.Multitool.Media.Files;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Core.Formats.Archives;

/// <summary>
///     Extracts THUG/THUG2 cutscene containers (.cut, .cut.ps2, .cut.xbx) — the engine's
///     CFileLibrary format (THUG source Sys/File/FileLibrary.{h,cpp}):
///     header { u32 version=1; i32 numFiles } + numFiles × { u32 offset; i32 size;
///     u32 nameQbKey; u32 extQbKey } + contiguous data blobs (little-endian on all platforms).
///     Payloads are keyed by an extension checksum (SKA/CAM/OBA anims, SKIN/MDL/GEOM models,
///     TEX textures, QB script, CIF object-binding list, CAS, WGT cutscene-head
///     mesh-scaling weight/index triples;
///     THUG2 adds SKE and "cifstruct" (the CIF replacement — a CStruct WriteToBuffer
///     stream, see <see cref="QbStructBuffer" />); bare THUG .cut masters add a
///     plaintext .q-style placement section). These extension checksums are NOT pak-style
///     QbKey(".ext") values — the map below comes from the case labels in
///     Sk/Objects/cutscenedetails.cpp:3098-3200.
///     Few TOC name keys resolve from the global dictionaries, so names are recovered from
///     the embedded QB script's CHECKSUM_NAME pairs and (bare .cut) the plaintext section's
///     identifiers, validated by hash before use. The object-binding table (THUG CIF:
///     u32 ver; i32 count; count × {obj, model, skeleton, anim, flags} — THUG2 cifstruct:
///     {Version, numObjects, camanimduration, Objects[]}) cross-links objects to sibling
///     entries and is exported as a JSON manifest during extraction.
/// </summary>
public static class CutArchive
{
    private const int HeaderSize = 8;
    private const int TocEntrySize = 16;
    private const int MaxFiles = 4096; // corpus max is 303; the engine's 128 cap is runtime-only

    private const uint ExtCif = 0x5AC14717;
    private const uint ExtSka = 0xEAB51346;
    private const uint ExtCam = 0x05CA1497;
    private const uint ExtOba = 0x2E4BF21B;
    private const uint ExtQb = 0x2BBEA5C3;
    private const uint ExtGeom = 0xE7308C1F; // PS2 geometry; Xbox cuts carry MDL instead
    private const uint ExtSkin = 0xFD8697E1;
    private const uint ExtMdl = 0x0524FD4E;
    private const uint ExtTex = 0x1512808D;
    private const uint ExtCas = 0xFFC529F4;
    private const uint ExtWgt = 0x2CD4107D;
    private const uint ExtSke = 0xEDD8D75F; // QbKey("ske"); THUG2 only
    private const uint ExtCif2 = 0x508AE2F2; // = QbKey("cifstruct"): THUG2 CIF replacement, CStruct stream
    private const uint ExtText = 0x2208E9E8; // bare-.cut masters: plaintext .q-style placement

    private static readonly Dictionary<uint, string> ExtensionByKey = new()
    {
        [ExtCif] = "cif",
        [ExtSka] = "ska",
        [ExtCam] = "cam",
        [ExtOba] = "oba",
        [ExtQb] = "qb",
        [ExtGeom] = "geom",
        [ExtSkin] = "skin",
        [ExtMdl] = "mdl",
        [ExtTex] = "tex",
        [ExtCas] = "cas",
        [ExtWgt] = "wgt",
        [ExtSke] = "ske",
        [ExtCif2] = "cif2",
        [ExtText] = "q"
    };

    // Payloads in the platform's compiled scene formats get the container's platform
    // suffix so extracted files route to the existing converters (.tex.xbx -> xbxtex etc.).
    private static readonly HashSet<uint> PlatformTypedKeys =
        [ExtGeom, ExtSkin, ExtMdl, ExtTex, ExtCas, ExtWgt];

    // Engine fetches these by (nameKey=0, extKey) wildcard — one per cutscene, named by role.
    private static readonly Dictionary<uint, string> SingletonRoleNames = new()
    {
        [ExtCif] = "objects",
        [ExtCif2] = "objects",
        [ExtCam] = "camera",
        [ExtOba] = "object",
        [ExtQb] = "cutscene",
        [ExtText] = "placement"
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    // QbKeys of the cifstruct component names (all field checksums hash lowercased).
    private static readonly uint FieldCamAnimDuration = QbKey.QbKey.HashLower("camanimduration");
    private static readonly uint FieldObjects = QbKey.QbKey.HashLower("Objects");
    private static readonly uint FieldObjectName = QbKey.QbKey.HashLower("ObjectName");
    private static readonly uint FieldType = QbKey.QbKey.HashLower("Type");
    private static readonly uint FieldSkeletonName = QbKey.QbKey.HashLower("SkeletonName");
    private static readonly uint FieldExternalModelFile = QbKey.QbKey.HashLower("ExternalModelFile");
    private static readonly uint FieldRefObjectName = QbKey.QbKey.HashLower("RefObjectName");

    /// <summary>
    ///     Structural probe: version 1, sane file count and a TOC starting the data region.
    ///     Ordered nonoverlapping blobs preserve the existing allowance of up to 64 bytes between blobs and at EOF.
    /// </summary>
    public static bool IsCut(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        return TryReadToc(stream, out _) != null;
    }

    /// <summary>Admits a physical CUT once and lists bounded metadata from that original retained handle.</summary>
    /// <param name="cutPath">The physical source and original member naming path.</param>
    /// <returns>The original ordered descriptors, including embedded names and platform suffixes.</returns>
    /// <exception cref="IOException">Full encoded admission, metadata or owned source retirement fails.</exception>
    /// <exception cref="InvalidDataException">The original CUT directory is malformed.</exception>
    public static List<ArchiveEntry> GetFileList(string cutPath)
    {
        return WithPhysicalInput(cutPath, stream => GetFileList(stream, cutPath));
    }

    /// <summary>Fully admits one borrowed CUT before listing metadata with bounded reads and no complete payload copy.</summary>
    /// <param name="stream">The stable readable, seekable zero-based source, left open with its incoming position preserved.</param>
    /// <param name="cutPath">The original naming path; this overload never opens it.</param>
    /// <returns>The original ordered names and descriptors from this exact source.</returns>
    /// <exception cref="IOException">Full-source admission, metadata reads or the original source-size envelope fails.</exception>
    /// <exception cref="InvalidDataException">The original CUT directory is malformed.</exception>
    internal static List<ArchiveEntry> GetFileList(Stream stream, string cutPath)
    {
        using var input = BorrowInput(stream);
        AdmitInput(input);
        var toc = ParseToc(input);
        return CreateEntries(input, toc, cutPath);
    }

    /// <summary>Lists one already owned capture after complete admission and original-handle retirement.</summary>
    /// <param name="preparation">The holder retained by the existing archive input owner.</param>
    /// <param name="cutPath">The unchanged naming path, never reopened.</param>
    /// <returns>The original ordered member descriptors from the same immutable snapshot.</returns>
    internal static List<ArchiveEntry> GetFileList(CutArchivePreparation preparation, string cutPath)
    {
        preparation.Initialize();
        var input = preparation.Stream;
        return CreateEntries(input, ParseToc(input), cutPath);
    }

    /// <summary>Builds original member names and descriptors from the same admitted source and validated directory.</summary>
    /// <param name="input">The stable complete CUT source used for local name harvesting.</param>
    /// <param name="toc">The original ordered directory, parsed once from that capture.</param>
    /// <param name="cutPath">The original naming path whose platform suffix remains member provenance.</param>
    /// <returns>The unchanged ordered descriptors, name resolution and duplicate-name disambiguation.</returns>
    private static List<ArchiveEntry> CreateEntries(Stream input, List<TocEntry> toc, string cutPath)
    {
        var names = ResolveNames(input, toc);
        var platformSuffix = GetPlatformSuffix(cutPath);

        var entries = new List<ArchiveEntry>(toc.Count);
        foreach (var e in toc)
        {
            var extension = ExtensionByKey.GetValueOrDefault(e.ExtKey, $"{e.ExtKey:x8}");
            var fileName = $"{names[e]}.{extension}";
            // The container suffix is provenance, not a claim that a consumer supports the payload.
            // Bare authoring CUTs naturally keep bare member names because their suffix is empty.
            if (PlatformTypedKeys.Contains(e.ExtKey))
            {
                fileName += platformSuffix;
            }

            entries.Add(new ArchiveEntry
            {
                Name = fileName,
                Directory = "",
                Size = e.Size,
                Offset = e.Offset,
                Crc = e.NameKey
            });
        }

        return entries;
    }

    /// <summary>Captures a physical CUT with bounded temporary storage and retires its original handle before extraction.</summary>
    /// <param name="cutPath">The physical source and original extraction naming path.</param>
    /// <param name="outputDir">The existing caller-selected destination.</param>
    /// <param name="onFileExtracted">The original completed-member callback.</param>
    /// <param name="token">Cancels before opening, during path planning and between complete member writes.</param>
    /// <exception cref="InvalidDataException">The original CUT parser or output-path admission rejects the input.</exception>
    /// <exception cref="IOException">Capture, member publication, manifest writing or output retirement fails.</exception>
    /// <exception cref="OperationCanceledException">The original extraction boundary observes cancellation.</exception>
    public static void ExtractFiles(string cutPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var preparation = new CutArchivePreparation(File.OpenRead(cutPath));
        WithOwnedInput(preparation, () =>
        {
            ExtractFiles(preparation, cutPath, outputDir, onFileExtracted, token);
            return true;
        });
    }

    /// <summary>Extracts one complete immutable capture without reopening its original naming path or copying each member.</summary>
    /// <param name="data">The caller-owned captured bytes, kept alive and unchanged through all callbacks.</param>
    /// <param name="cutPath">The original naming path; it is not opened or required to exist.</param>
    /// <param name="outputDir">The existing destination; all member and manifest paths are preflighted before directories.</param>
    /// <param name="onFileExtracted">Receives unchanged counts only after a complete member publishes.</param>
    /// <param name="token">The original path and entry cancellation token; admitted writes finish without interruption.</param>
    /// <exception cref="ArgumentNullException">The captured data is null.</exception>
    /// <exception cref="InvalidDataException">The original CUT grammar or contained output paths are invalid.</exception>
    /// <exception cref="IOException">Member publication, manifest writing or retained output retirement fails.</exception>
    /// <exception cref="OperationCanceledException">Cancellation is observed during path planning or between members.</exception>
    /// <remarks>
    /// Capture's initial cancellation check belongs to the physical wrapper. This core keeps its original parser-first
    /// precedence and final-callback behavior: cancellation from the final callback does not prevent manifest writing.
    /// The existing byte-array API borrows its capture without making a new copy. Member I/O and metadata parsing
    /// use the same bounded stream implementation as physical input. Existing outputs remain replaceable and no
    /// captured-source alias rejection is introduced. Parsed names, strings and manifest objects remain result storage.
    /// </remarks>
    internal static void ExtractFiles(byte[] data, string cutPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        using var input = new BorrowedMemoryReadStream(data);
        ExtractAdmitted(input, cutPath, outputDir, onFileExtracted, token);
    }

    /// <summary>Admits and extracts a stable borrowed source without reopening its path or releasing its owner.</summary>
    /// <param name="stream">The stable readable, seekable complete source; its incoming position is preserved.</param>
    /// <param name="cutPath">Original output naming and manifest provenance only.</param>
    /// <param name="outputDir">The existing output root.</param>
    /// <param name="onFileExtracted">The original completed-member callback.</param>
    /// <param name="token">Checked before admission and at the original path and member boundaries.</param>
    /// <exception cref="IOException">Complete encoded admission, metadata or output fails.</exception>
    /// <exception cref="InvalidDataException">The original directory or paths are invalid.</exception>
    /// <exception cref="OperationCanceledException">An original cancellation boundary observes the caller token.</exception>
    /// <remarks>Complete admission and metadata are noncancellable as the old capture was. Owners carried by failure
    /// markers must retire before the caller releases this borrowed source. No snapshot or complete source array is created.</remarks>
    internal static void ExtractFiles(Stream stream, string cutPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var input = BorrowInput(stream);
        AdmitInput(input);
        ExtractAdmitted(input, cutPath, outputDir, onFileExtracted, token);
    }

    /// <summary>Extracts from the retained snapshot after closing its original handle, preserving alias replacement.</summary>
    /// <param name="preparation">The owned complete capture, retained behind failed output prerequisites.</param>
    /// <param name="cutPath">Original naming and manifest provenance only.</param>
    /// <param name="outputDir">The existing destination.</param>
    /// <param name="onFileExtracted">The original completed-member callback.</param>
    /// <param name="token">Original path and member boundaries; preparation remains noncancellable.</param>
    internal static void ExtractFiles(CutArchivePreparation preparation, string cutPath, string outputDir,
        Action<int, int>? onFileExtracted = null, CancellationToken token = default)
    {
        preparation.Initialize();
        ExtractAdmitted(preparation.Stream, cutPath, outputDir, onFileExtracted, token);
    }

    /// <summary>Parses one admitted source once and publishes members before producing its unchanged binding manifest.</summary>
    /// <param name="input">The complete admitted borrowed source, or the legacy caller's already captured bytes.</param>
    /// <param name="cutPath">Original naming and provenance.</param>
    /// <param name="outputDir">The existing output root, preflighted before any directory creation.</param>
    /// <param name="onFileExtracted">The unchanged completed-member callback.</param>
    /// <param name="token">Original entry-boundary cancellation; final callback cancellation still permits the manifest.</param>
    private static void ExtractAdmitted(Stream input, string cutPath, string outputDir,
        Action<int, int>? onFileExtracted, CancellationToken token)
    {
        var toc = ParseToc(input);
        var entries = CreateEntries(input, toc, cutPath);
        var archiveName = ArchiveNaming.GetExtractionStem(cutPath);
        var outputRoot = Path.GetFullPath(outputDir);
        var extractDir = ArchiveExtractionPath.GetContainedPath(
            outputRoot, archiveName, "CUT extraction directory");
        var exportPaths = new string[entries.Count];
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            exportPaths[i] = ArchiveExtractionPath.GetContainedPath(
                extractDir, entries[i].Name, "CUT entry");
        }

        var manifestPath = ArchiveExtractionPath.GetContainedPath(
            outputRoot, archiveName + ".cif.json", "CUT manifest");
        Directory.CreateDirectory(extractDir);

        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var entry = entries[i];
            TransactionalOutputFile.WriteTransactionallyOwned(exportPaths[i], [], stage =>
                MediaOutputFileWriter.Write(stage, output =>
                {
                    using var payload = new BorrowedReadOnlyRangeStream(input, entry.Offset, entry.Size);
                    payload.CopyTo(output, 64 * 1024);
                }, cleanupFailureDataKey: "CutArchive.OutputCleanupFailure", cancellationToken: CancellationToken.None),
                temporaryExtension: ".bin", cancellationToken: CancellationToken.None);
            onFileExtracted?.Invoke(i + 1, entries.Count);
        }

        var manifest = BuildManifest(Path.GetFileName(cutPath), input, toc, entries);
        File.WriteAllText(manifestPath,
            JsonSerializer.Serialize(manifest, JsonOptions));
    }

    /// <summary>Runs one physical listing with its original handle retained through complete admission and metadata.</summary>
    /// <typeparam name="TResult">The operation's unchanged result shape.</typeparam>
    /// <param name="path">The physical input opened once with read sharing.</param>
    /// <param name="operation">The synchronous operation borrowing this exact handle.</param>
    /// <returns>The completed result after source retirement.</returns>
    /// <exception cref="IOException">Opening, reading or retiring the original source fails.</exception>
    /// <remarks>No temporary copy is required for listing. Marked failures retain the original source for cleanup.</remarks>
    private static TResult WithPhysicalInput<TResult>(string path, Func<Stream, TResult> operation)
    {
        var source = File.OpenRead(path);
        return WithOwnedInput(new MediaInputOwner(source), () => operation(source));
    }

    /// <summary>Completes one operation while retaining its input behind any failed output or preparation owners.</summary>
    /// <typeparam name="TResult">The unchanged operation result.</typeparam>
    /// <param name="owner">The existing owner of the original source or prepared snapshot.</param>
    /// <param name="operation">The synchronous operation borrowing this owner.</param>
    /// <returns>The result after successful input retirement.</returns>
    /// <remarks>Original errors are preserved when cleanup also fails; explicit retry uses the existing Shared marker.</remarks>
    private static TResult WithOwnedInput<TResult>(IAsyncDisposable owner, Func<TResult> operation)
    {
        var result = default(TResult)!;
        Exception? failure = null;
        try
        {
            result = operation();
        }
        catch (Exception error)
        {
            failure = error;
        }
        if (failure?.Data[StreamingMediaProcess.RetirementDataKey] is IAsyncDisposable upstream)
        {
            failure.Data[StreamingMediaProcess.RetirementDataKey] = new MediaInputOwner(upstream, owner);
        }
        else
        {
            try
            {
                RetireSourceAsync(owner).GetAwaiter().GetResult();
            }
            catch (Exception cleanup)
            {
                if (failure is null)
                {
                    failure = cleanup;
                }
                else
                {
                    failure.Data["CutArchive.SourceCleanupFailure"] = cleanup;
                }
                failure.Data[StreamingMediaProcess.RetirementDataKey] = owner;
            }
        }
        if (failure is not null)
        {
            ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return result;
    }

    /// <summary>Awaits one fresh Shared source-retirement attempt, preserving its retryable failure.</summary>
    /// <param name="owner">The existing source owner, retained by a failure marker if this attempt fails.</param>
    /// <returns>Completion of this one retirement attempt.</returns>
    private static async Task RetireSourceAsync(IAsyncDisposable owner) => await owner.DisposeAsync().ConfigureAwait(false);

    /// <summary>Borrows the complete zero-based source while retaining its original int-sized admission envelope.</summary>
    /// <param name="stream">The caller's stable readable, seekable source, whose position and lifetime remain borrowed.</param>
    /// <returns>An independent bounded cursor; disposing it does not close the source.</returns>
    /// <exception cref="ArgumentNullException">The source is null.</exception>
    /// <exception cref="ArgumentException">The source cannot read or seek.</exception>
    /// <exception cref="IOException">The source exceeds the legacy complete-capture length envelope.</exception>
    internal static BorrowedReadOnlyRangeStream BorrowInput(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("CUT input must be readable and seekable.", nameof(stream));
        }
        var length = stream.Length;
        if (length > int.MaxValue)
        {
            throw new IOException("The file is too long. This operation is currently limited to supporting files less than 2 gigabytes in size.");
        }
        return new BorrowedReadOnlyRangeStream(stream, 0, length);
    }

    /// <summary>Validates every captured encoded byte before parsing the directory or creating any output.</summary>
    /// <param name="input">The complete independent source cursor, rewound after successful admission.</param>
    /// <exception cref="IOException">An original source read or premature end prevents complete admission.</exception>
    /// <remarks>Admission intentionally has no cancellation checks, matching the old synchronous full-file read.
    /// One 64 KiB buffer is reused; opaque members and ignored alignment bytes receive the same admission.</remarks>
    private static void AdmitInput(Stream input)
    {
        input.Position = 0;
        var buffer = new byte[64 * 1024];
        var remaining = input.Length;
        while (remaining > 0)
        {
            var count = (int)Math.Min(buffer.Length, remaining);
            input.ReadExactly(buffer.AsSpan(0, count));
            remaining -= count;
        }
        input.Position = 0;
    }

    // -------------------------------------------------------------------
    // Container parsing
    // -------------------------------------------------------------------

    /// <summary>Applies the unchanged directory grammar to the same admitted source used by all metadata and members.</summary>
    /// <param name="input">The admitted complete source; this method never opens a path or acquires ownership.</param>
    /// <returns>The original ordered validated directory.</returns>
    /// <exception cref="InvalidDataException">The unchanged directory grammar rejects the source.</exception>
    private static List<TocEntry> ParseToc(Stream input)
    {
        var toc = TryReadToc(input, out var reason);
        return toc ?? throw new InvalidDataException($"Not a CUT container: {reason}");
    }

    private static List<TocEntry>? TryReadToc(Stream stream, out string reason)
    {
        reason = "";
        if (stream.Length < HeaderSize + TocEntrySize)
        {
            reason = "file too small";
            return null;
        }

        stream.Position = 0;
        using var reader = new BinaryReader(stream, Encoding.ASCII, true);
        var version = reader.ReadUInt32();
        var numFiles = reader.ReadInt32();
        if (version != 1)
        {
            reason = $"version {version} (expected 1)";
            return null;
        }

        if (numFiles is < 1 or > MaxFiles)
        {
            reason = $"file count {numFiles} out of range";
            return null;
        }

        var dataStart = HeaderSize + numFiles * TocEntrySize;
        if (dataStart > stream.Length)
        {
            reason = "TOC runs past end of file";
            return null;
        }

        // The first blob starts exactly where the TOC ends — an exact anchor that ties
        // offset[0] to numFiles, so random data essentially never passes this probe.
        // Subsequent blobs are ascending and non-overlapping; the writer aligns most of
        // them but occasionally leaves padding (corpus max gap and tail are both 48 bytes).
        const int maxAlignmentGap = 64;
        var toc = new List<TocEntry>(numFiles);
        var previousEnd = (long)dataStart;
        for (var i = 0; i < numFiles; i++)
        {
            var entry = new TocEntry(reader.ReadUInt32(), reader.ReadInt32(),
                reader.ReadUInt32(), reader.ReadUInt32());
            var gap = entry.Offset - previousEnd;
            if (i == 0 && entry.Offset != dataStart)
            {
                reason = $"first blob at 0x{entry.Offset:X}, expected TOC end 0x{dataStart:X}";
                return null;
            }

            if (entry.Size < 0 || gap is < 0 or > maxAlignmentGap)
            {
                reason = $"entry {i} breaks blob ordering (gap {gap})";
                return null;
            }

            previousEnd = entry.Offset + entry.Size;
            toc.Add(entry);
        }

        var tail = stream.Length - previousEnd;
        if (tail is < 0 or > maxAlignmentGap)
        {
            reason = $"blobs end at 0x{previousEnd:X} but file is 0x{stream.Length:X} bytes";
            return null;
        }

        return toc;
    }

    private static string GetPlatformSuffix(string cutPath)
    {
        var name = Path.GetFileName(cutPath).ToLowerInvariant();
        var idx = name.LastIndexOf(".cut", StringComparison.Ordinal);
        return idx < 0 ? "" : name[(idx + 4)..]; // "" for bare .cut, else ".ps2"/".xbx"/".ngc"
    }

    // -------------------------------------------------------------------
    // Name resolution: embedded QB pairs -> plaintext identifiers -> global
    // dictionaries -> role names for zero-key singletons -> hex fallback.
    // -------------------------------------------------------------------

    /// <summary>Preserves local/global/hex naming precedence and original duplicate disambiguation over admitted member ranges.</summary>
    /// <param name="input">The admitted original source.</param>
    /// <param name="toc">The original directory order.</param>
    /// <returns>One unchanged resolved stem per original directory entry.</returns>
    private static Dictionary<TocEntry, string> ResolveNames(Stream input, List<TocEntry> toc)
    {
        var harvested = HarvestLocalNames(input, toc);

        var names = new Dictionary<TocEntry, string>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in toc)
        {
            string name;
            if (e.NameKey != 0)
            {
                name = harvested.GetValueOrDefault(e.NameKey)
                       ?? QbKey.QbKey.TryResolve(e.NameKey)
                       ?? $"{e.NameKey:x8}";
                name = SanitizeFileName(name);
            }
            else
            {
                name = SingletonRoleNames.GetValueOrDefault(e.ExtKey, $"{e.Offset:x8}");
            }

            if (!used.Add(name + e.ExtKey))
            {
                name = $"{name}_{e.Offset:x8}";
            }

            names[e] = name;
        }

        return names;
    }

    /// <summary>Reads only embedded script and placement metadata through bounded borrowed ranges.</summary>
    /// <param name="input">The complete admitted source retained by the caller.</param>
    /// <param name="toc">Directory entries whose nonzero keys may receive original local names.</param>
    /// <returns>Hash-verified names in the unchanged script/placement discovery precedence.</returns>
    private static Dictionary<uint, string> HarvestLocalNames(Stream input, List<TocEntry> toc)
    {
        var wanted = toc.Where(e => e.NameKey != 0).Select(e => e.NameKey).ToHashSet();
        var harvested = new Dictionary<uint, string>();

        foreach (var e in toc)
        {
            if (e.ExtKey == ExtQb)
            {
                using var payload = new BorrowedReadOnlyRangeStream(input, e.Offset, e.Size);
                using var observed = new SourceReadObservationStream(payload, allowSeek: true);
                try
                {
                    var qb = QbFile.Parse(observed, "embedded.qb");
                    observed.ThrowIfSourceFailed();
                    foreach (var (checksum, name) in qb.LocalNames)
                    {
                        if (wanted.Contains(checksum))
                        {
                            harvested.TryAdd(checksum, name);
                        }
                    }
                }
                catch (Exception error) when ((error is not IOException || error is InvalidDataException)
                    && error is not OperationCanceledException
                    && error.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable)
                {
                    observed.ThrowIfSourceFailed(error);
                    // Malformed embedded script: fall back to the other naming tiers.
                }
            }
            else if (e.ExtKey == ExtText)
            {
                using var payload = new BorrowedReadOnlyRangeStream(input, e.Offset, e.Size);
                CutPlaintextNameScanner.Visit(payload, candidate =>
                {
                    var lower = QbKey.QbKey.HashLower(candidate);
                    if (wanted.Contains(lower))
                    {
                        harvested.TryAdd(lower, candidate);
                    }

                    var exact = QbKey.QbKey.Hash(candidate);
                    if (wanted.Contains(exact))
                    {
                        harvested.TryAdd(exact, candidate);
                    }
                });
            }
        }

        return harvested;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return name.Any(c => invalid.Contains(c))
            ? string.Concat(name.Select(c => invalid.Contains(c) ? '_' : c))
            : name;
    }

    // -------------------------------------------------------------------
    // CIF object-binding manifest
    // -------------------------------------------------------------------

    /// <summary>Builds the unchanged manifest and binding metadata from the same admitted source and member descriptors.</summary>
    /// <param name="sourceName">The original source filename serialized as provenance.</param>
    /// <param name="input">The admitted source whose fixed CIF or structured CIF metadata is borrowed.</param>
    /// <param name="toc">The unchanged directory.</param>
    /// <param name="entries">The corresponding original resolved member names.</param>
    /// <returns>The unchanged manifest fields and optional object bindings.</returns>
    private static CutManifest BuildManifest(string sourceName, Stream input,
        List<TocEntry> toc, List<ArchiveEntry> entries)
    {
        // The same name key legitimately tags several entries (a character's SKA, SKE,
        // SKIN, and TEX all carry its checksum), so CIF cross-links resolve per type class.
        var animFileByKey = new Dictionary<uint, string>();
        var modelFileByKey = new Dictionary<uint, string>();
        var manifestEntries = new List<CutManifestEntry>(toc.Count);
        for (var i = 0; i < toc.Count; i++)
        {
            var e = toc[i];
            if (e.NameKey != 0)
            {
                if (e.ExtKey is ExtSka or ExtOba)
                {
                    animFileByKey.TryAdd(e.NameKey, entries[i].Name);
                }
                else if (e.ExtKey is ExtSkin or ExtMdl or ExtGeom)
                {
                    modelFileByKey.TryAdd(e.NameKey, entries[i].Name);
                }
            }

            manifestEntries.Add(new CutManifestEntry
            {
                File = entries[i].Name,
                Type = ExtensionByKey.GetValueOrDefault(e.ExtKey, $"0x{e.ExtKey:X8}"),
                NameChecksum = e.NameKey != 0 ? $"0x{e.NameKey:X8}" : null,
                Size = e.Size
            });
        }

        List<CutManifestObject>? objects = null;
        float? camAnimDuration = null;
        var cif = toc.FirstOrDefault(e => e.ExtKey == ExtCif);
        if (cif.Size >= 8)
        {
            using var payload = new BorrowedReadOnlyRangeStream(input, cif.Offset, cif.Size);
            objects = TryParseCif(payload, animFileByKey, modelFileByKey);
        }
        else
        {
            var cifStruct = toc.FirstOrDefault(e => e.ExtKey == ExtCif2);
            if (cifStruct.Size > 0)
            {
                using var payload = new BorrowedReadOnlyRangeStream(input, cifStruct.Offset, cifStruct.Size);
                objects = TryParseCifStruct(payload,
                    animFileByKey, modelFileByKey, out camAnimDuration);
            }
        }

        return new CutManifest
        {
            Source = sourceName,
            CamAnimDuration = camAnimDuration,
            Files = manifestEntries,
            Objects = objects
        };
    }

    /// <summary>
    ///     CIF payload (cutscenedetails.cpp:3673-3716): u32 version, u32 numObjects,
    ///     then numObjects × 5×u32 { objectName, modelName, skeletonName, animName, flags }.
    /// </summary>
    /// <param name="cif">The exact borrowed fixed-record member, positioned at its start.</param>
    /// <param name="animFileByKey">Existing animation member bindings.</param>
    /// <param name="modelFileByKey">Existing model member bindings.</param>
    /// <returns>The unchanged bindings, or null for a negative count or mismatched exact extent.</returns>
    private static List<CutManifestObject>? TryParseCif(Stream cif,
        Dictionary<uint, string> animFileByKey, Dictionary<uint, string> modelFileByKey)
    {
        var reader = new BorrowedBinaryReader(cif);
        Span<byte> header = stackalloc byte[8];
        reader.Read(0, header);
        var count = BitConverter.ToInt32(header[4..]);
        if (count < 0 || reader.Length != 8L + count * 20L)
        {
            return null;
        }

        var objects = new List<CutManifestObject>(count);
        Span<byte> record = stackalloc byte[20];
        for (var i = 0; i < count; i++)
        {
            reader.Read(8L + i * 20L, record);
            var obj = BitConverter.ToUInt32(record);
            var model = BitConverter.ToUInt32(record[4..]);
            var skeleton = BitConverter.ToUInt32(record[8..]);
            var anim = BitConverter.ToUInt32(record[12..]);
            var flags = BitConverter.ToUInt32(record[16..]);

            objects.Add(new CutManifestObject
            {
                Name = DescribeKey(obj),
                Model = DescribeKey(model),
                Skeleton = DescribeKey(skeleton),
                Anim = DescribeKey(anim),
                Flags = flags != 0 ? $"0x{flags:X8}" : null,
                IsSkater = (flags & 0x80000000) != 0 ? true : null,
                IsHead = (flags & 0x40000000) != 0 ? true : null,
                AnimFile = animFileByKey.GetValueOrDefault(anim),
                ModelFile = modelFileByKey.GetValueOrDefault(model)
            });
        }

        return objects;
    }

    /// <summary>
    ///     THUG2 "cifstruct" payload: a CStruct WriteToBuffer stream of
    ///     { Version, numObjects, camanimduration, Objects = array of struct
    ///     { ObjectName, Type, [SkeletonName], [ExternalModelFile], [RefObjectName] } }.
    ///     Field names are matched by QbKey; unknown/anonymous components are ignored
    ///     (the raw payload is still extracted alongside).
    /// </summary>
    /// <param name="payload">The borrowed exact structured member, left open.</param>
    /// <param name="animFileByKey">Existing animation bindings.</param>
    /// <param name="modelFileByKey">Existing model bindings.</param>
    /// <param name="camAnimDuration">The unchanged optional authored camera duration.</param>
    /// <returns>The unchanged object list, or null for malformed serialized metadata.</returns>
    private static List<CutManifestObject>? TryParseCifStruct(Stream payload,
        Dictionary<uint, string> animFileByKey, Dictionary<uint, string> modelFileByKey,
        out float? camAnimDuration)
    {
        camAnimDuration = null;
        using var observed = new SourceReadObservationStream(payload, allowSeek: true);
        List<QbStructBuffer.Component> components;
        try
        {
            components = QbStructBuffer.Parse(observed);
            observed.ThrowIfSourceFailed();
        }
        catch (InvalidDataException error) when (error.Data[StreamingMediaProcess.RetirementDataKey] is not IAsyncDisposable)
        {
            observed.ThrowIfSourceFailed(error);
            return null;
        }

        List<CutManifestObject>? objects = null;
        foreach (var component in components)
        {
            if (component.NameChecksum == FieldCamAnimDuration && component.Value is float duration)
            {
                camAnimDuration = duration;
            }
            else if (component.NameChecksum == FieldObjects && component.Value is QbStructBuffer.Array array)
            {
                objects = array.Elements
                    .OfType<List<QbStructBuffer.Component>>()
                    .Select(fields => ParseCifStructObject(fields, animFileByKey, modelFileByKey))
                    .ToList();
            }
        }

        return objects;
    }

    private static CutManifestObject ParseCifStructObject(List<QbStructBuffer.Component> fields,
        Dictionary<uint, string> animFileByKey, Dictionary<uint, string> modelFileByKey)
    {
        uint objectName = 0, typeName = 0, skeletonName = 0, refObjectName = 0;
        string? externalModelFile = null;
        foreach (var f in fields)
        {
            if (f.NameChecksum == FieldObjectName && f.Value is uint obj)
            {
                objectName = obj;
            }
            else if (f.NameChecksum == FieldType && f.Value is uint type)
            {
                typeName = type;
            }
            else if (f.NameChecksum == FieldSkeletonName && f.Value is uint skel)
            {
                skeletonName = skel;
            }
            else if (f.NameChecksum == FieldRefObjectName && f.Value is uint refObj)
            {
                refObjectName = refObj;
            }
            else if (f.NameChecksum == FieldExternalModelFile && f.Value is string ext)
            {
                externalModelFile = ext;
            }
        }

        return new CutManifestObject
        {
            Name = DescribeKey(objectName),
            Type = DescribeKey(typeName),
            Skeleton = DescribeKey(skeletonName),
            RefObject = DescribeKey(refObjectName),
            ExternalModelFile = externalModelFile,
            AnimFile = animFileByKey.GetValueOrDefault(objectName),
            ModelFile = modelFileByKey.GetValueOrDefault(objectName)
        };
    }

    private static string? DescribeKey(uint key)
    {
        return key == 0 ? null : QbKey.QbKey.TryResolve(key) ?? $"0x{key:X8}";
    }

    private readonly record struct TocEntry(uint Offset, int Size, uint NameKey, uint ExtKey);

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class CutManifest
    {
        public string Source { get; init; } = "";
        public float? CamAnimDuration { get; init; } // cifstruct only (seconds)
        public List<CutManifestEntry> Files { get; init; } = [];
        public List<CutManifestObject>? Objects { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class CutManifestEntry
    {
        public string File { get; init; } = "";
        public string Type { get; init; } = "";
        public string? NameChecksum { get; init; }
        public long Size { get; init; }
    }

    // Public getters form the JSON manifest and are read by System.Text.Json.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private sealed class CutManifestObject
    {
        public string? Name { get; init; }
        public string? Model { get; init; }
        public string? Skeleton { get; init; }
        public string? Anim { get; init; }
        public string? Flags { get; init; }
        public bool? IsSkater { get; init; }
        public bool? IsHead { get; init; }
        public string? Type { get; init; } // cifstruct only (e.g. SkinnedModel)
        public string? RefObject { get; init; } // cifstruct only
        public string? ExternalModelFile { get; init; } // cifstruct only
        public string? AnimFile { get; init; }
        public string? ModelFile { get; init; }
    }
}
