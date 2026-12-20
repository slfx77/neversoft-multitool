using System.Collections.Concurrent;
using NeversoftMultitool.Core;
using NeversoftMultitool.Core.Rendering.Level2d;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ddm;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.N64;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skin;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Script;

namespace NeversoftMultitool;

internal static class MeshConverterTabFileScanner
{
    /// <summary>Scans one retained original loose input or archive occurrence using the GUI's row and companion classification.</summary>
    /// <param name="source">The original source, retained by the caller through scanning and subsequent preparation.</param>
    /// <param name="cancellationToken">Cancels before and after the existing format-specific scan.</param>
    /// <returns>The same-source row, or null when its existing reader does not admit the input.</returns>
    /// <remarks>Archive display paths are not physical paths: they use the same empty relative root as GUI archive scans.
    /// The selected entry and its companion resolver are borrowed unchanged, without enumeration or reopening.</remarks>
    internal static MeshFileEntry? ScanFile(AssetSource source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string path;
        string rootDirectory;
        if (source is ArchiveAssetSource archive)
        {
            path = archive.DisplayName;
            rootDirectory = string.Empty;
        }
        else
        {
            path = source.FileSystemPath ?? throw new ArgumentException("An original physical or archive source is required.", nameof(source));
            rootDirectory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        }
        var entry = TryScanEntry(source, path, rootDirectory,
            null, null, null, cancellationToken);
        if (entry is not null)
        {
            ThpsPsxSkaterRows.ApplySingle(entry, cancellationToken);
            PsxSpiderManCharacterRows.ApplySingle(entry, cancellationToken);
            ThpsPsxLevelRows.ApplySingle(entry, cancellationToken);
            PsxLevelNameRows.Apply([entry], cancellationToken);
            Thps4PcLevelRows.Apply([entry], cancellationToken);
            if (source is ArchiveAssetSource selected)
            {
                Thug2PackedLevelRows.ApplyArchive(selected.Backend, [entry], cancellationToken);
            }
            else
            {
                Thug2XbxLevelRows.Apply([entry], cancellationToken);
            }
            ThugPs2LevelRows.ApplySingle(entry, cancellationToken);
        }
        cancellationToken.ThrowIfCancellationRequested();
        return entry;
    }

    private static readonly IComparer<MeshFileEntry> RelativePathComparer =
        Comparer<MeshFileEntry>.Create(static (left, right) =>
            StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));

    public static MeshScanSummary AnalyzeDirectory(string inputDir, CancellationToken ct = default)
    {
        var allFiles = EnumerateFiles(inputDir, ct);
        return new MeshScanSummary(
            MeshConverterTabScanAnalysis.FindUnsupportedFiles(PspRemixLevelRows.InputsToProbe(allFiles, ct)),
            MeshConverterTabScanAnalysis.CountPotentiallySupportedFiles(allFiles));
    }

    public static List<MeshFileEntry> ScanDirectory(
        string inputDir,
        ExploreSourceLifetime sourceOwner,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        var buckets = ClassifyFiles(inputDir, ct);
        var remixRows = PspRemixLevelRows.FromFolder(inputDir, buckets.XbxSceneFiles, ct);

        var ddmCompanionPaths = DdmCompanionIdentity.FindCompanionPsxPaths(
            buckets.DdmFiles,
            buckets.PsxFiles);

        var results = new ConcurrentBag<MeshFileEntry>();
        var p8Levels = new P8J2MeFolderLevels();
        foreach (var canvas in buckets.HandsetCanvasFiles)
        {
            AddIfNotNull(results, J2meRiderRows.TryCreateProject8(new FileSystemAssetSource(canvas), ct));
            p8Levels.AddExtracted(canvas, ct);
        }
        var pgLevels = new PgJ2MeLevelCatalog();
        var thawLevels = new ThawJ2MeLevelCatalog();
        foreach (var root in buckets.DhjHandsetRoots)
        {
            foreach (var row in DhjLevelRows.Read(root, inputDir, ct, includeRiders: true))
            {
                results.Add(row);
            }
        }
        foreach (var package in buckets.HandsetJarFiles)
        {
            if (DhjLevelRows.Read(package, inputDir, ct, includeRiders: true) is { Count: > 0 } downhillJam)
            {
                foreach (var row in downhillJam)
                {
                    results.Add(row);
                }
                continue;
            }
            var jarSource = new FileSystemAssetSource(package);
            foreach (var row in ReadHandsetJarRows(pgLevels, jarSource, inputDir, ct))
            {
                results.Add(row);
            }
            var hasThawLevels = ThawJ2MeLevelCatalog.ContainsScenes(package, ct);
            if (!(hasThawLevels || HandsetLevelArchiveCatalog.HasSceneInputs(package, ct)) ||
                sourceOwner.OpenFolderArchive(package, ct, ".jar", ArchiveAssetType.Jar) is not { } jar)
            {
                continue;
            }

            foreach (var level in HandsetLevelArchiveCatalog.ReadEarlyLevels(jar, ct)
                         .Concat(p8Levels.ReadPacked(jar, ct)))
            {
                results.Add(J2MeLevelRow(level, inputDir));
            }
            if (!hasThawLevels)
            {
                continue;
            }

            foreach (var primary in jar.Entries.Where(entry => JamdatArchive.IsFirstChunk(entry.Name)))
            {
                if (sourceOwner.OpenNested(jar, primary, ct) is not { } nested)
                {
                    continue;
                }

                foreach (var level in thawLevels.ReadArchive(jar, primary, nested.FileSystem, ct))
                {
                    results.Add(J2MeLevelRow(level, null));
                }
                AddIfNotNull(results, J2meRiderRows.TryCreateThaw(new ArchiveAssetSource(jar, primary), nested.FileSystem,
                    jarSource, ct));
            }
        }
        foreach (var level in p8Levels.UnmatchedExtracted)
        {
            results.Add(J2MeLevelRow(level, inputDir));
        }
        foreach (var game in buckets.JamdatFiles)
        {
            if (sourceOwner.OpenFolderArchive(game, ct, ".0", ArchiveAssetType.Jamdat) is { } archive)
            {
                foreach (var level in thawLevels.ReadLoose(game, archive.FileSystem, ct))
                {
                    results.Add(J2MeLevelRow(level, inputDir));
                }
                AddIfNotNull(results, J2meRiderRows.TryCreateThaw(new FileSystemAssetSource(game), archive.FileSystem, null, ct));
            }
        }
        foreach (var level in Thps4J2MeLevel2DSource.ReadFolder(inputDir, ct)
                     .Concat(ThugGameMidletLevelCatalog.ReadFolder(inputDir, ct))
                     .Concat(ThugScreenLevelCatalog.ReadFolder(inputDir, ct)))
        {
            results.Add(J2MeLevelRow(level, inputDir));
        }
        var processed = 0;

        void Report()
        {
            if (progress == null)
            {
                return;
            }

            var count = Interlocked.Increment(ref processed);
            progress.Report(count);
        }

        var parallelOptions = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount)
        };

        Parallel.ForEach(buckets.DdmFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanDdmFile(new FileSystemAssetSource(file), file, inputDir));
            Report();
        });

        Parallel.ForEach(
            buckets.PsxFiles.Where(file =>
                !ddmCompanionPaths.Contains(file)),
            parallelOptions,
            file =>
            {
                AddIfNotNull(results, ScanPsxFile(new FileSystemAssetSource(file), file, inputDir));
                Report();
            });

        Parallel.ForEach(buckets.N64ModelFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanN64ModelFile(new FileSystemAssetSource(file), file, inputDir));
            Report();
        });

        foreach (var path in buckets.N64Cartridges)
        {
            foreach (var row in N64SkaterRows.ReadCartridge(path, inputDir, sourceOwner, ct))
            {
                results.Add(row);
                Report();
            }
        }

        Parallel.ForEach(buckets.GbaLevelFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, GbaMeshRows.TryCreate(new FileSystemAssetSource(file), MeshFileKind.GbaLevel,
                file, MakeRelativePath(file, inputDir)));
            Report();
        });

        Parallel.ForEach(buckets.GbcFiles, parallelOptions, file =>
        {
            var source = new FileSystemAssetSource(file);
            foreach (var entry in GbcLevelTabOperations.Scan(source, file, inputDir, ct)
                         .Concat(SkaterSelectArtwork.GbcRows(source, ct)))
            {
                results.Add(entry);
            }

            Report();
        });

        Parallel.ForEach(buckets.GbaModelFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, GbaMeshRows.TryCreate(new FileSystemAssetSource(file), MeshFileKind.GbaModel,
                file, MakeRelativePath(file, inputDir)));
            Report();
        });

        foreach (var row in GbaMeshRows.ScanFolderCartridges(buckets.GbaCartridges, inputDir, sourceOwner, Report, ct))
        {
            results.Add(row);
        }
        foreach (var row in Thps3SkaterRows.ScanFolder(buckets.SkaterRosters, inputDir, sourceOwner, ct))
            results.Add(row);

        foreach (var row in Thug2XbxSkaterRows.Scan(buckets.Thug2Profiles.Concat(buckets.Thug2ScriptPackages), inputDir, ct))
        {
            results.Add(row);
        }
        foreach (var row in PspRemixSkaterRows.Scan(buckets.Thug2Profiles.Concat(buckets.PspProject8ActorSources), ct))
        {
            results.Add(row);
        }
        foreach (var row in ThawXenSkaterRows.Scan(buckets.ThawXenProfiles, inputDir, ct))
        {
            results.Add(row);
        }
        foreach (var row in P8SkaterRows.Scan(buckets.P8Profiles, inputDir, ct))
        {
            results.Add(row);
        }

        foreach (var path in buckets.ZodiacArchives)
        {
            if (ZodiacLevelCatalog.OpenFolderArchive(path, sourceOwner, ct) is { } archive)
            {
                foreach (var rider in ZodiacRiderRows.Read(archive, inputDir))
                {
                    results.Add(rider);
                }
                foreach (var member in ZodiacLevelCatalog.ReadArchive(archive, ct))
                {
                    results.Add(ZodiacLevelRows.Create(member, inputDir));
                }
            }
            Report();
        }

        foreach (var path in buckets.NgageArchives)
        {
            if (sourceOwner.OpenFolderArchive(path, ct, ".dz", ArchiveAssetType.Dtrz) is { } archive)
            {
                foreach (var source in NgageLevelCatalog.ReadArchive(archive, ct))
                {
                    AddIfNotNull(results, ScanPsxFile(source, source.DisplayName, inputDir, isRegisteredNgageLevel: true));
                }
                foreach (var row in NgageSkaterRows.ReadArchive(archive, inputDir, ct))
                {
                    results.Add(row);
                }
            }
            Report();
        }

        foreach (var path in buckets.NdsCartridges)
        {
            if (sourceOwner.OpenFolderArchive(path, ct, ".nds", ArchiveAssetType.Nds) is { } cart)
            {
                var skaters = NdsSkaterCatalog.ReadCartridge(cart, sourceOwner, ct);
                foreach (var actor in skaters)
                {
                    ct.ThrowIfCancellationRequested();
                    AddIfNotNull(results, NdsSkaterRows.Create(actor, inputDir));
                }
                foreach (var level in NdsLevelCatalog.ReadCartridge(cart, sourceOwner, ct,
                             openedMainGob: skaters.FirstOrDefault()?.Source.Backend))
                    results.Add(NdsLevelRow(level, inputDir));
            }
            Report();
        }

        Parallel.ForEach(buckets.NdsGeometryFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanNdsGeometryFile(new FileSystemAssetSource(file), file, inputDir));
            Report();
        });

        Parallel.ForEach(buckets.RwDffFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanRwDffFile(new FileSystemAssetSource(file), file, inputDir));
            Report();
        });

        Parallel.ForEach(buckets.RwBspFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanRwBspFile(new FileSystemAssetSource(file), file, inputDir));
            Report();
        });

        Parallel.ForEach(buckets.ColFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanColFile(new FileSystemAssetSource(file), file, inputDir, ct));
            Report();
        });

        Parallel.ForEach(buckets.NavigationFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, NavigationMeshRows.TryCreate(new FileSystemAssetSource(file), file,
                MakeRelativePath(file, inputDir), ct));
            Report();
        });

        Parallel.ForEach(buckets.Ps2SceneFiles, parallelOptions, file =>
        {
            AddIfNotNull(results,
                ScanPs2SceneFile(new FileSystemAssetSource(file), file, inputDir, buckets.IskinStems));
            Report();
        });

        Parallel.ForEach(buckets.Ps2GeomFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanPs2GeomFile(new FileSystemAssetSource(file), file, inputDir));
            Report();
        });

        Parallel.ForEach(buckets.XbxSceneFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanXbxSceneFile(new FileSystemAssetSource(file), file, inputDir, cancellationToken: ct));
            Report();
        });

        Parallel.ForEach(buckets.PakSceneFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanAmbiguousSceneFile(file, inputDir, buckets.IskinStems));
            Report();
        });

        Parallel.ForEach(buckets.PakWorldzoneFiles, parallelOptions, file =>
        {
            AddIfNotNull(results, ScanPakWorldzoneFile(new FileSystemAssetSource(file), file, inputDir));
            Report();
        });

        var list = results.ToList();
        list.AddRange(remixRows);
        foreach (var catalog in buckets.DhjWiiCatalogs)
        {
            list.AddRange(DhjWiiCourseRows.Read(catalog, inputDir, ct));
        }
        Ps3ParkRows.AddFolder(list, buckets.Ps3ParkPackages, inputDir, sourceOwner, ct);
        Xbox360ParkRows.AddFolder(list, buckets.Xbox360ParkPackages, sourceOwner, ct);
        foreach (var package in buckets.ProvingGroundXenPropPackages)
        {
            try
            {
                if (sourceOwner.OpenFolderArchive(package, ct, ".xen", ArchiveAssetType.Pak) is not { } archive)
                {
                    continue;
                }
                foreach (var model in ProvingGroundXenPropSource.FindModels(archive, ct))
                {
                    if (ScanFile(model, ct) is { IsProvingGroundXenProp: true } row)
                    {
                        list.Add(row);
                    }
                }
            }
            catch (Exception failure) when (ArchiveFileSystem.IsUnmarkedInputFailure(failure) &&
                                            failure is InvalidDataException or IOException)
            {
                ct.ThrowIfCancellationRequested();
            }
        }
        Thps3Ps2LevelRows.ApplyFolder(inputDir, list, buckets.Thps3Ps2ParkSources, sourceOwner, ct);
        Thps4PcLevelRows.Apply(list, ct);
        Thug2XbxLevelRows.Apply(list, ct);
        Thug2PackedLevelRows.AddFolder(list, buckets.Thug2ScriptPackages, sourceOwner, ct);
        ThugPs2LevelRows.ApplyFolder(inputDir, list, buckets.ThugPs2Wads, sourceOwner, ct);
        var discs = new ThpsPsxInstallDiscs(sourceOwner, ct);
        ThpsPsxLevelRows.AddFolder(inputDir, buckets.PsxExecutables, discs, list, ct);
        ThpsPsxSkaterRows.AddFolder(inputDir, buckets.PsxExecutables, discs, list, ct);
        PsxSpiderManCharacterRows.ApplyFolder(inputDir, buckets.PsxExecutables, discs, list, ct);
        PsxLevelNameRows.Apply(list, ct);
        list.Sort(RelativePathComparer);
        return list;
    }

    /// <summary>
    ///     THPS3 repeats some root character assets verbatim inside level PREs.
    ///     Showing every copy produces indistinguishable rows and, more importantly,
    ///     makes the nested package copy the animation panel's source. Remove only a
    ///     nested RW-DFF whose mesh and same-stem TEX payloads both exactly match a
    ///     root-archive entry with the same filename. Nested-only variants, missing
    ///     companions, and package-specific texture variants remain separate rows.
    /// </summary>
    private static List<MeshFileEntry> RemoveNestedRwDffCopiesThatMatchRoot(
        List<MeshFileEntry> entries, CancellationToken ct)
    {
        var removed = new HashSet<MeshFileEntry>();
        var candidateGroups = entries
            .Where(static entry => entry is { IsRwDff: true, Source: ArchiveAssetSource })
            .GroupBy(static entry => entry.FileName, StringComparer.OrdinalIgnoreCase)
            .Where(static group => group.Count() > 1);

        foreach (var candidateGroup in candidateGroups)
        {
            ct.ThrowIfCancellationRequested();
            var groupEntries = candidateGroup.ToList();
            var candidates = groupEntries.Select(entry =>
            {
                ct.ThrowIfCancellationRequested();
                return new ArchiveRwDffCopyCandidate(
                    entry.FileName,
                    ((ArchiveAssetSource)entry.Source).Backend.FileSystem.NestingDepth,
                    TryFingerprintRwDffWithTexture(entry));
            }).ToList();
            var keep = ArchiveRwDffCopyDeduplicator.SelectIndicesToKeep(candidates).ToHashSet();

            for (var index = 0; index < groupEntries.Count; index++)
            {
                if (!keep.Contains(index))
                {
                    removed.Add(groupEntries[index]);
                }
            }
        }

        return removed.Count == 0
            ? entries
            : entries.Where(entry => !removed.Contains(entry)).ToList();
    }

    private static ArchiveRwDffFingerprint? TryFingerprintRwDffWithTexture(MeshFileEntry entry)
    {
        try
        {
            var stem = Path.GetFileNameWithoutExtension(entry.Source.EntryName);
            var textureBytes = entry.Source.TryReadCompanion(stem + ".tex");
            if (textureBytes == null)
            {
                return null;
            }

            return ArchiveRwDffCopyDeduplicator.Fingerprint(entry.Source.ReadBytes(), textureBytes);
        }
        catch
        {
            // Deduplication is best-effort. A read failure must not hide an entry
            // or turn an otherwise successful archive scan into a failure.
            return null;
        }
    }

    /// <summary>
    ///     Entry point used when the user picks a single archive file. Routes THAW
    ///     worldzone PAKs to the single-entry worldzone path; for other archive
    ///     types (WAD, PRE, PRE3/PRX, PKR, non-worldzone PAK), borrows the retained archive
    ///     and enumerates every entry that looks like a supported mesh file —
    ///     including entries inside NESTED archives (THPS3 packs its level .bsp
    ///     and .skn inside .pre entries of SKATE3.WAD). Phase 1 walks the entry
    ///     tables breadth-first (collecting .iskin.ps2 stems across all levels so
    ///     pre-compiled skins defer to their companions); phase 2 probes the
    ///     candidates in parallel. Archive-backed rows preserve their original
    ///     <see cref="ArchiveAssetSource" /> and companion lookup identity.
    /// </summary>
    /// <param name="archivePath">The exact physical container or loose file retained by the source owner.</param>
    /// <param name="sourceOwner">Owns the original archive and all nested archives used by the returned rows.</param>
    /// <param name="progress">Receives the number of completed candidate probes.</param>
    /// <param name="ct">Cancels scanning without discarding ownership of already opened children.</param>
    /// <returns>Supported model and level rows in relative-path order.</returns>
    /// <remarks>The caller completes the scan, retains the owner through row use, and drains readers before retirement.</remarks>
    /// <exception cref="ArgumentException">The requested path does not belong to the retained source.</exception>
    /// <exception cref="OperationCanceledException">The scan or source generation was canceled.</exception>
    public static List<MeshFileEntry> ScanOwnedArchive(
        string archivePath,
        ExploreSourceLifetime sourceOwner,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        sourceOwner.ValidateScanSource(archivePath, directory: false);
        ct.ThrowIfCancellationRequested();
        if (QbNavigationMesh.IsCandidateFileName(archivePath))
        {
            var source = new FileSystemAssetSource(archivePath);
            var row = NavigationMeshRows.TryCreate(source, archivePath, source.EntryName, ct);
            progress?.Report(1);
            return row is null ? [] : [row];
        }

        if (DhjWiiCourseRows.IsCatalogPackage(archivePath) &&
            DhjWiiCourseRows.Read(archivePath, null, ct) is { Count: > 0 } wiiCourses)
        {
            return [.. wiiCourses];
        }
        if (Path.GetFileName(archivePath) == "a.class")
        {
            var rider = J2meRiderRows.TryCreateProject8(new FileSystemAssetSource(archivePath), ct);
            return rider is null ? [] : [rider];
        }

        if (EndsWith(archivePath, ".gbc"))
        {
            var source = new FileSystemAssetSource(archivePath);
            return [.. GbcLevelTabOperations.Scan(source, archivePath, "", ct), .. SkaterSelectArtwork.GbcRows(source, ct)];
        }

        if (EndsWith(archivePath, PspLevelFile.Suffix))
        {
            return PspRemixLevelRows.FromLooseFile(archivePath, ct);
        }

        if (P8XenParkSource.FindExpandedPackage(archivePath) is not null)
        {
            var source = new FileSystemAssetSource(archivePath);
            return ScanFile(source, ct) is { IsP8XenPark: true } park ? [park] : [];
        }

        // Worldzone PAKs stay on their dedicated single-entry path. Extension-gated:
        // the content check alone also matches archives that merely CONTAIN worldzone
        // PAKs (DATAP.WAD embeds 52 of them) and would list the whole archive as one
        // "mesh" named after itself.
        if ((EndsWith(archivePath, ".pak.ps2") || EndsWith(archivePath, ".pak")) &&
            Ps2WorldzoneDetection.IsWorldzonePak(archivePath))
        {
            var worldzone = ScanPakWorldzoneFile(new FileSystemAssetSource(archivePath), archivePath, rootDir: "");
            return worldzone != null ? [worldzone] : [];
        }

        // FileOpenPicker can only filter on the final ".psp" suffix. Keep the
        // broader CUT backend opt-in behind the exact physical Remix container
        // name so selecting a .cut.ps2 (or any other PSP file) cannot widen the
        // mesh archive domain.
        var isPhysicalPspCut = Path.GetFileName(archivePath).EndsWith(
            ".cut.psp", StringComparison.OrdinalIgnoreCase);
        var backend = sourceOwner.BorrowArchive(includeCut: isPhysicalPspCut, includeZip: true);
        if (backend == null)
        {
            if (EndsWith(archivePath, ".psx"))
            {
                var row = ScanFile(new FileSystemAssetSource(archivePath), ct);
                progress?.Report(1);
                return row is { IsPsx: true } ? [row] : [];
            }

            return [];
        }

        if (isPhysicalPspCut && backend.Type != ArchiveAssetType.Cut)
        {
            return [];
        }

        // Parse the authored ownership table once from this exact backend. The
        // immutable map is shared by the parallel entry probes; malformed or
        // incomplete ownership simply leaves every affected skin rigid.
        PspCutSkinRigResolver.Map? pspCutRigMap = null;
        if (isPhysicalPspCut)
        {
            _ = PspCutSkinRigResolver.TryRead(backend, out pspCutRigMap);
        }

        PspPakSkinRigResolver.Map? pspPakRigMap = null;
        if (Path.GetFileName(archivePath).EndsWith(".pak.psp", StringComparison.OrdinalIgnoreCase))
        {
            _ = PspPakSkinRigResolver.TryRead(backend, out pspPakRigMap);
        }

        var parkRows = new List<MeshFileEntry>();
        var children = new Dictionary<(ArchiveAssetBackend Parent, ArchiveEntry Entry), ArchiveAssetBackend?>();
        var (workItems, iskinStems, skaterIdle, skaterProfile) = CollectArchiveWorkItems(backend, sourceOwner, parkRows, children, ct);
        if (backend.Type == ArchiveAssetType.N64 && N64SkaterRows.IsSupported(archivePath))
        {
            var namedRows = N64SkaterRows.Read(backend, folder: null, ct);
            workItems.RemoveAll(item => ReferenceEquals(item.Backend, backend) && namedRows.ContainsKey(item.Entry));
            parkRows.AddRange(namedRows.Values);
        }
        if (backend.Type == ArchiveAssetType.Dtrz)
        {
            foreach (var actor in NgageSkaterCatalog.ReadArchive(backend, ct))
            {
                if (NgageSkaterRows.Create(actor, "", ct) is not { } row)
                {
                    continue;
                }
                workItems.RemoveAll(item => ReferenceEquals(item.Backend, backend) && ReferenceEquals(item.Entry, actor.Source.Entry));
                parkRows.Add(row);
            }
        }

        var remixRows = PspRemixLevelRows.FromArchive(backend, ct);
        if (remixRows.Count > 0)
        {
            workItems.RemoveAll(item => ReferenceEquals(item.Backend, backend) && remixRows.ContainsKey(item.Entry));
            parkRows.AddRange(remixRows.Values);
        }

        var results = new ConcurrentBag<MeshFileEntry>();
        var processed = 0;
        var parallelOptions = new ParallelOptions
        {
            CancellationToken = ct,
            MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount)
        };

        Parallel.ForEach(workItems, parallelOptions, item =>
        {
            var source = new ArchiveAssetSource(item.Backend, item.Entry);
            var virtualPath = $"{item.Backend.DisplayPath}::{item.Entry.FullName}";
            if (EndsWith(item.Entry.Name, ".gbc"))
            {
                foreach (var row in GbcLevelTabOperations.Scan(source, virtualPath, "", ct)
                             .Concat(SkaterSelectArtwork.GbcRows(source, ct)))
                {
                    results.Add(row);
                }

                if (progress != null)
                {
                    progress.Report(Interlocked.Increment(ref processed));
                }

                return;
            }

            var entry = item.IsWorldzoneProbe
                ? ScanPakWorldzoneFile(source, virtualPath, rootDir: "")
                : TryScanEntry(
                    source,
                    virtualPath,
                    rootDir: "",
                    iskinStems,
                    pspCutRigMap,
                    pspPakRigMap,
                    ct);
            if (skaterIdle is not null && entry is { IsRwDff: true })
            {
                entry.Thps3IdleSource = Thps3SkaterIdleSource.Resolve(source, skaterIdle, ct);
            }
            AddIfNotNull(results, entry);

            if (progress != null)
            {
                progress.Report(Interlocked.Increment(ref processed));
            }
        });

        var list = RemoveNestedRwDffCopiesThatMatchRoot(results.ToList(), ct);
        if (backend.Type == ArchiveAssetType.Nds &&
            (backend.FindByPath("vvobj/generated/gob/main.gob") ?? backend.FindByPath("gob/mainUS.gob")) is { } gobEntry &&
            children.TryGetValue((backend, gobEntry), out var gob) && gob is not null)
        {
            foreach (var actor in NdsSkaterCatalog.ReadCartridge(backend, sourceOwner, ct, gob))
            {
                if (NdsSkaterRows.Create(actor, null) is { } row) list.Add(row);
            }
        }
        Thps3Ps2LevelRows.ApplyArchive(backend, list, sourceOwner, children, ct);
        Thug2PackedLevelRows.ApplyArchive(backend, list, ct);
        ThugPs2LevelRows.ApplyArchive(backend, list, ct);
        ThpsPsxLevelRows.ApplyDisc(backend, list, ct);
        ThpsPsxSkaterRows.ApplyDisc(backend, list, ct);
        PsxSpiderManCharacterRows.ApplyDisc(backend, list, ct);
        PsxLevelNameRows.Apply(list, ct);
        list.AddRange(parkRows);
        if (backend.Type == ArchiveAssetType.Jar)
        {
            list.AddRange(DhjLevelRows.Read(archivePath, null, ct, includeRiders: true));
        }
        list.AddRange(PspRemixSkaterPortraits.ReadArchive(backend, ct).Select(PspRemixSkaterRows.Create));
        if (P8SkaterRows.IsProfilePackage(Path.GetFileName(archivePath)) &&
            P8SkaterCatalog.ReadArchive(backend, ct) is { ProfileSource: { } profileSource } project8)
        {
            list.AddRange(project8.Entries.Select(actor => P8SkaterRows.Create(project8, actor,
                Path.GetDirectoryName(project8.ProfilePath)!, profileSource)));
        }
        if (Path.GetFileName(archivePath).Equals("qb.pak.xen", StringComparison.OrdinalIgnoreCase)
            && ThawXenSkaterCatalog.ReadArchive(backend, ct) is { } wasteland
            && backend.FindByPath("scripts/game/skater/skater_profile.qb.xen") is { } profileEntry)
        {
            var member = new ArchiveAssetSource(backend, profileEntry);
            list.AddRange(wasteland.Entries.Select(actor => ThawXenSkaterRows.Create(wasteland, actor,
                Path.GetDirectoryName(wasteland.ProfilePath)!, member)));
        }
        if (Thug2XbxSkaterRows.IsPackage(archivePath) &&
            Thug2XbxSkaterCatalog.ReadArchive(backend, ct, out var packedProfile) is { } underground && packedProfile is not null)
        {
            list.AddRange(underground.FixedSkaters.Select(actor => Thug2XbxSkaterRows.Create(underground, actor,
                underground.DataDirectory, packedProfile)));
        }
        var shopRows = Thps4Ps2SkaterRows.ReadArchive(backend, sourceOwner, null,
            (parent, entry, token) => children.TryGetValue((parent, entry), out var existing)
                ? existing : sourceOwner.OpenNested(parent, entry, token), ct);
        if (shopRows is not null)
        {
            list.AddRange(shopRows);
        }
        else if (skaterProfile is not null)
        {
            list.AddRange(Thps3SkaterRows.Read(skaterProfile, skaterProfile.EntryName, ct));
        }
        var pieces = list.Where(row => row.IsNdsGeometry && row.Source is ArchiveAssetSource)
            .Select(row => new NdsLevelCatalog.Piece((ArchiveAssetSource)row.Source, row.FileName,
                row.MeshCount, row.TriangleCount));
        var levels = NdsLevelCatalog.FromScannedPieces(pieces, ct).Select(level => NdsLevelRow(level, null)).ToArray();
        list.AddRange(levels);
        list.Sort(RelativePathComparer);
        return list;
    }

    /// <summary>
    ///     One synthetic row per DS LEVEL, because a DS level is not a file: it is a
    ///     model set whose pieces are separate container entries authored in world
    ///     space. The per-piece rows stay — they are perfectly good models — and this
    ///     adds the whole level beside them for the Levels tab.
    ///     A set is a level when the cart NAMES it one; that needs the cart's code, so
    ///     a bare extracted .gob contributes no level rows and the tab simply shows
    ///     nothing rather than guessing from size.
    /// </summary>
    internal static MeshFileEntry NdsLevelRow(NdsLevelCatalog.Level level, string? folder)
    {
        var container = level.Source.Backend;
        var display = NdsSetNames.DisplayName(level.Name);
        var path = folder is null ? container.DisplayPath :
            Path.Combine(Path.GetDirectoryName(container.ArchivePath)!, container.DisplayPath);
        return new MeshFileEntry
        {
            FileName = NdsSetNames.ToStem(display),
            BrowserName = display,
            FilePath = $"{path}::{level.Name}",
            RelativePath = folder is null ? display : $"{Path.GetRelativePath(folder, container.ArchivePath)}::{display}",
            Format = "DS Level",
            HasSupportedLevelObjectCompanion = NdsLevelEntities.DataFileFor(level.Name) is { } props &&
                container.FindByPath(props) is not null,
            ObjectCount = level.Pieces,
            MeshCount = level.Groups,
            TriangleCount = level.Triangles,
            Source = level.Source
        };
    }

    private static MeshFileEntry J2MeLevelRow(HandsetLevel2DSource level, string? folder)
    {
        var source = level.Member;
        var path = source.DisplayName;
        var relative = path;
        if (folder is not null)
        {
            relative = source is ArchiveAssetSource packed
                ? $"{Path.GetRelativePath(folder, packed.Backend.ArchivePath)}::{packed.Entry.FullName}"
                : Path.GetRelativePath(folder, path);
        }

        var selection = level.MemberSelection is { } key ? $"::{key}" : "";
        return new MeshFileEntry
        {
            FileName = level.DisplayName,
            FilePath = path + selection,
            RelativePath = relative + selection,
            Format = level.Format,
            Source = source,
            HandsetLevel = level,
            ObjectCount = 0,
            MeshCount = 0
        };
    }

    private static IEnumerable<MeshFileEntry> ReadHandsetJarRows(PgJ2MeLevelCatalog catalog, AssetSource package,
        string? folder, CancellationToken token)
    {
        var levels = catalog.Read(package, token, out var originalPackageHash);
        foreach (var level in levels)
            yield return J2MeLevelRow(level, folder);
        if (originalPackageHash is not null)
        {
            yield return J2meRiderRows.Create(package, originalPackageHash);
        }
        else if (J2meRiderRows.TryCreateProject8(package, token) is { } rider)
        {
            yield return rider;
        }
    }

    /// <summary>
    ///     Breadth-first walk over an archive and its nested archives, returning
    ///     scan candidates plus the .iskin.ps2 stem set across ALL levels. Only
    ///     nested-container payloads are read here; candidate payloads wait for
    ///     the parallel phase. Every opened child is registered with the source owner.
    /// </summary>
    /// <param name="root">The original borrowed root backend.</param>
    /// <param name="sourceOwner">Retains every opened child through subsequent preview and export reads.</param>
    /// <param name="parkRows">Receives rows already identified by an archive's own catalog.</param>
    /// <param name="children">Retains the exact already-opened child occurrences for named park binding.</param>
    /// <param name="ct">Cancels further traversal after preserving ownership of opened children.</param>
    /// <returns>Ordered scan candidates and the complete set of precompiled-skin companion stems.</returns>
    private static (List<ArchiveScanItem> WorkItems, HashSet<string> IskinStems,
        AssetSource? SkaterIdle, AssetSource? SkaterProfile) CollectArchiveWorkItems(
        ArchiveAssetBackend root, ExploreSourceLifetime sourceOwner, List<MeshFileEntry> parkRows,
        Dictionary<(ArchiveAssetBackend Parent, ArchiveEntry Entry), ArchiveAssetBackend?> children, CancellationToken ct)
    {
        var workItems = new List<ArchiveScanItem>();
        AssetSource? skaterIdle = null;
        var skaterProfile = Thps3SkaterRows.FindArchiveProfile(root);
        var iskinStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var p8Levels = new P8J2MeLevelCatalog();
        var pgLevels = new PgJ2MeLevelCatalog();
        var thawLevels = new ThawJ2MeLevelCatalog();
        if (root.Type == ArchiveAssetType.Jamdat && root.FileSystem.Parent is null)
        {
            parkRows.AddRange(thawLevels.ReadLoose(root.ArchivePath, root.FileSystem, ct)
                .Select(level => J2MeLevelRow(level, null)));
            if (J2meRiderRows.TryCreateThaw(new FileSystemAssetSource(root.ArchivePath), root.FileSystem, null, ct) is { } looseRider)
            {
                parkRows.Add(looseRider);
            }
        }
        var pending = new Queue<(ArchiveAssetBackend Backend, AssetSource? Package)>();
        pending.Enqueue((root, root.Type == ArchiveAssetType.Jar && root.FileSystem.Parent is null
            ? new FileSystemAssetSource(root.ArchivePath) : null));

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (backend, package) = pending.Dequeue();
            if (backend.Type == ArchiveAssetType.Jar)
            {
                parkRows.AddRange(HandsetLevelArchiveCatalog.ReadEarlyLevels(backend, ct)
                    .Concat(p8Levels.ReadArchive(backend, ct))
                    .Select(level => J2MeLevelRow(level, null)));
                if (package is not null)
                    parkRows.AddRange(ReadHandsetJarRows(pgLevels, package, null, ct));
            }
            if (backend.Type == ArchiveAssetType.Zodiac)
            {
                parkRows.AddRange(ZodiacRiderRows.Read(backend, folder: null));
                parkRows.AddRange(ZodiacLevelCatalog.ReadArchive(backend, ct)
                    .Select(member => ZodiacLevelRows.Create(member, "")));
            }

            foreach (var archiveEntry in backend.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var name = archiveEntry.Name;

                if (EndsWith(name, ".gbc"))
                {
                    if (archiveEntry.Size is 1048576 or 2097152)
                    {
                        workItems.Add(new ArchiveScanItem(backend, archiveEntry, IsWorldzoneProbe: false));
                    }

                    continue;
                }

                if (EndsWith(name, ".iskin.ps2"))
                {
                    iskinStems.Add(StripCompoundExtension(name));
                }

                if (IsScanCandidate(name))
                {
                    workItems.Add(new ArchiveScanItem(backend, archiveEntry, IsWorldzoneProbe: false));
                    continue;
                }

                if (EndsWith(name, ".pak.ps2") || EndsWith(name, ".pak"))
                {
                    // A .pak entry is either a THAW worldzone (probe it as one in
                    // the parallel phase) or a plain nested archive to recurse.
                    byte[] data;
                    try
                    {
                        data = backend.ReadEntryBytes(archiveEntry);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or EndOfStreamException)
                    {
                        continue;
                    }

                    if (Ps2WorldzoneDetection.IsWorldzonePak(data))
                    {
                        workItems.Add(new ArchiveScanItem(backend, archiveEntry, IsWorldzoneProbe: true));
                        continue;
                    }
                }

                // Some retail PREs contain non-archive leaf names with parent segments.
                // Check the nested format before creating a virtual archive reference.
                if (!ArchiveTypeDetector.CanNest(name))
                {
                    continue;
                }
                var nested = sourceOwner.OpenNested(backend, archiveEntry, ct);
                if (nested != null)
                {
                    children.Add((backend, archiveEntry), nested);
                    if (nested.Type == ArchiveAssetType.Jamdat)
                    {
                        parkRows.AddRange(thawLevels.ReadArchive(backend, archiveEntry, nested.FileSystem, ct)
                            .Select(level => J2MeLevelRow(level, null)));
                        if (package is not null && J2meRiderRows.TryCreateThaw(new ArchiveAssetSource(backend, archiveEntry),
                                nested.FileSystem, package, ct) is { } thawRider)
                        {
                            parkRows.Add(thawRider);
                        }
                    }
                    if (ReferenceEquals(backend, root))
                    {
                        skaterIdle ??= Thps3SkaterIdleSource.FindNestedIdle(backend, archiveEntry, nested);
                        skaterProfile ??= Thps3SkaterRows.FindNestedProfile(backend, archiveEntry, nested);
                    }
                    pending.Enqueue((nested, nested.Type == ArchiveAssetType.Jar
                        ? new ArchiveAssetSource(backend, archiveEntry) : null));
                }
            }
        }

        return (workItems, iskinStems, skaterIdle, skaterProfile);
    }

    /// <summary>
    ///     True when the entry name matches any suffix <see cref="TryScanEntry" />
    ///     can route. Worldzone PAKs are deliberately excluded so archive
    ///     enumeration keeps falling through to nested-archive opening; object
    ///     DDMs are placement companions, not standalone meshes.
    /// </summary>
    private static bool IsScanCandidate(string name)
    {
        return MeshTypeDetector.IsMeshCandidate(name) && !MeshTypeDetector.IsObjectDdm(name);
    }

    /// <summary>
    ///     Single-file picker for a worldzone PAK. Kept for backwards compat with
    ///     the existing SelectArchive_Click handler.
    /// </summary>
    public static MeshFileEntry? ScanSingleArchiveAsWorldzone(string pakFile)
    {
        return ScanPakWorldzoneFile(new FileSystemAssetSource(pakFile), pakFile,
            rootDir: Path.GetDirectoryName(pakFile) ?? "");
    }

    internal static string StripCompoundExtension(string filename)
    {
        return MeshTypeDetector.GetStem(filename);
    }

    private static List<string> EnumerateFiles(string inputDir, CancellationToken ct)
    {
        var list = new List<string>();
        foreach (var file in Directory.EnumerateFiles(inputDir, "*", SearchOption.AllDirectories))
        {
            ct.ThrowIfCancellationRequested();
            list.Add(file);
        }

        return list;
    }

    /// <summary>
    ///     Tries each per-format scan in suffix-priority order for a single entry
    ///     (used by archive enumeration where one entry can only match one format).
    /// </summary>
    /// <param name="source">The original archive occurrence, retained by the caller through scanning.</param>
    /// <param name="displayPath">The original archive-qualified path displayed in the Models list.</param>
    /// <param name="rootDir">The root used to format the relative display path.</param>
    /// <param name="iskinStems">Existing loose skinned variants used to exclude duplicate PS2 rows.</param>
    /// <param name="pspCutRigMap">The existing CUT-local PSP skeleton bindings, when available.</param>
    /// <param name="pspPakRigMap">The existing PAK-local PSP skeleton bindings, when available.</param>
    /// <param name="ct">Cancels before and after complete ambiguous-payload admission.</param>
    /// <returns>The format-specific row retaining its original source, or null when no reader accepts it.</returns>
    /// <exception cref="OperationCanceledException">The archive scan was canceled.</exception>
    private static MeshFileEntry? TryScanEntry(
        AssetSource source,
        string displayPath,
        string rootDir,
        HashSet<string>? iskinStems,
        PspCutSkinRigResolver.Map? pspCutRigMap,
        PspPakSkinRigResolver.Map? pspPakRigMap,
        CancellationToken ct)
    {
        var name = source.EntryName;
        if (MeshTypeDetector.IsObjectDdm(name))
        {
            return null;
        }

        var route = MeshTypeDetector.DetectByName(name);
        byte[]? preparedData = null;

        // Bare .skin/.mdl carry no kind in their name — resolve from content so a
        // THAW PC scene reaches the scene reader instead of the PS2 skin reader.
        if (route is { Kind: MeshFileKind.None, RequiresContentProbe: true })
        {
            ct.ThrowIfCancellationRequested();
            preparedData = source.ReadBytes();
            ct.ThrowIfCancellationRequested();
            route = MeshTypeDetector.DetectNested(name, preparedData);
            ct.ThrowIfCancellationRequested();
        }

        return route.Kind switch
        {
            MeshFileKind.Ps2Scene => ScanPs2SceneFile(source, displayPath, rootDir, iskinStems, preparedData),
            MeshFileKind.Ps2Geom => ScanPs2GeomFile(source, displayPath, rootDir),
            MeshFileKind.XbxScene => ScanXbxSceneFile(
                source, displayPath, rootDir, pspCutRigMap, pspPakRigMap, preparedData, ct),
            MeshFileKind.Collision => ScanColFile(source, displayPath, rootDir, ct),
            MeshFileKind.Navigation => NavigationMeshRows.TryCreate(source, displayPath, MakeRelativePath(displayPath, rootDir), ct),
            MeshFileKind.RenderWareDff => ScanRwDffFile(source, displayPath, rootDir),
            MeshFileKind.RenderWareBsp => ScanRwBspFile(source, displayPath, rootDir),
            MeshFileKind.Ddm => ScanDdmFile(source, displayPath, rootDir),
            MeshFileKind.N64Model => ScanN64ModelFile(source, displayPath, rootDir),
            MeshFileKind.GbaLevel or MeshFileKind.GbaModel => GbaMeshRows.TryCreate(source, route.Kind, displayPath,
                source is ArchiveAssetSource archived ? archived.Entry.FullName : MakeRelativePath(displayPath, rootDir)),
            MeshFileKind.NdsGeometry => ScanNdsGeometryFile(source, displayPath, rootDir),
            MeshFileKind.NdsCollision => ScanNdsCollisionFile(source, displayPath),
            MeshFileKind.Psx => ScanPsxFile(source, displayPath, rootDir),
            _ => null
        };
    }

    private static bool EndsWith(string name, string suffix)
        => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);

    private static MeshScanFileBuckets ClassifyFiles(string inputDir, CancellationToken ct)
    {
        var buckets = new MeshScanFileBuckets();
        foreach (var file in EnumerateFiles(inputDir, ct))
        {
            var fileName = Path.GetFileName(file);
            if (fileName == "a.class")
            {
                buckets.HandsetCanvasFiles.Add(file);
                continue;
            }
            if (fileName == "bi.class" && Path.GetDirectoryName(file) is { } handsetRoot)
            {
                buckets.DhjHandsetRoots.Add(handsetRoot);
                continue;
            }
            if (EndsWith(fileName, ".jar"))
            {
                buckets.HandsetJarFiles.Add(file);
                continue;
            }
            if (JamdatArchive.IsFirstChunk(fileName))
            {
                buckets.JamdatFiles.Add(file);
                continue;
            }
            if (Ps3ParkRows.IsPrimary(fileName))
            {
                buckets.Ps3ParkPackages.Add(file);
                continue;
            }
            if (P8XenParkSource.IsPackage(fileName) ||
                (ProvingGroundXenParkSource.IsPackage(fileName) && ProvingGroundXenParkSource.FindPackage(file) is not null))
            {
                buckets.Xbox360ParkPackages.Add(file);
                continue;
            }
            if (ProvingGroundXenPropSource.IsInstallPackage(file))
            {
                buckets.ProvingGroundXenPropPackages.Add(file);
                continue;
            }
            if (fileName.Equals("qb.pak.xen", StringComparison.OrdinalIgnoreCase))
            {
                buckets.ThawXenProfiles.Add(file);
            }
            if (DhjWiiCourseRows.IsCatalogPackage(fileName))
            {
                buckets.DhjWiiCatalogs.Add(file);
            }
            if (P8SkaterRows.IsProfilePackage(fileName))
            {
                buckets.P8Profiles.Add(file);
            }
            if (Thps3Ps2LevelRows.IsCatalogCandidate(fileName))
            {
                buckets.Thps3Ps2ParkSources.Add(file);
            }
            if (fileName.Equals("qb_scripts.prx", StringComparison.OrdinalIgnoreCase))
            {
                buckets.Thug2ScriptPackages.Add(file);
                continue;
            }
            if (Thug2XbxSkaterRows.IsLooseProfile(file, fileName))
            {
                buckets.Thug2Profiles.Add(file);
                continue;
            }
            if (PspProject8SkaterPortraits.IsInstallMarker(fileName))
            {
                buckets.PspProject8ActorSources.Add(file);
            }
            if (ThugPs2LevelRows.IsDiscPath(file))
            {
                buckets.ThugPs2Wads.Add(file);
                continue;
            }
            if (ThpsPsxRoster.IsExecutable(fileName) || PsxSpiderManCharacterModels.IsRetailBoot(fileName) ||
                fileName.StartsWith("SLUS_", StringComparison.OrdinalIgnoreCase) &&
                ThpsPsxLevelCatalog.ExecutableNames.Contains(fileName, StringComparer.OrdinalIgnoreCase))
            {
                buckets.PsxExecutables.Add(file);
                continue;
            }
            if (Thps3SkaterRows.Classify(file, fileName) is { } roster)
            {
                buckets.SkaterRosters.Add(roster);
                continue;
            }
            if (ZodiacLevelCatalog.IsLevelArchiveName(fileName))
            {
                buckets.ZodiacArchives.Add(file);
                continue;
            }
            if (NgageLevelCatalog.IsArchiveName(fileName))
            {
                buckets.NgageArchives.Add(file);
                continue;
            }
            if (EndsWith(fileName, ".gbc"))
            {
                buckets.GbcFiles.Add(file);
                continue;
            }
            if (EndsWith(fileName, ".nds"))
            {
                buckets.NdsCartridges.Add(file);
                continue;
            }

            if (EndsWith(fileName, ".z64"))
            {
                buckets.N64Cartridges.Add(file);
                continue;
            }

            if (MeshTypeDetector.IsWorldzoneCandidate(fileName))
            {
                buckets.PakWorldzoneFiles.Add(file);
                continue;
            }

            if (MeshTypeDetector.IsObjectDdm(fileName))
            {
                continue;
            }

            var route = MeshTypeDetector.DetectByName(fileName);
            switch (route.Kind)
            {
                case MeshFileKind.Ddm:
                    buckets.DdmFiles.Add(file);
                    break;
                case MeshFileKind.N64Model:
                    buckets.N64ModelFiles.Add(file);
                    break;
                case MeshFileKind.GbaLevel:
                    buckets.GbaLevelFiles.Add(file);
                    break;
                case MeshFileKind.GbaModel:
                    buckets.GbaModelFiles.Add(file);
                    break;
                case MeshFileKind.NdsGeometry:
                    buckets.NdsGeometryFiles.Add(file);
                    break;
                case MeshFileKind.Psx:
                    buckets.PsxFiles.Add(file);
                    break;
                case MeshFileKind.RenderWareDff:
                    buckets.RwDffFiles.Add(file);
                    break;
                case MeshFileKind.RenderWareBsp:
                    buckets.RwBspFiles.Add(file);
                    break;
                case MeshFileKind.Collision:
                    buckets.ColFiles.Add(file);
                    break;
                case MeshFileKind.Navigation:
                    buckets.NavigationFiles.Add(file);
                    break;
                case MeshFileKind.Ps2Geom:
                    buckets.Ps2GeomFiles.Add(file);
                    break;
                case MeshFileKind.XbxScene:
                    buckets.XbxSceneFiles.Add(file);
                    break;
                case MeshFileKind.Ps2Scene:
                    buckets.Ps2SceneFiles.Add(file);
                    if (string.Equals(route.Suffix, ".iskin.ps2", StringComparison.Ordinal))
                    {
                        buckets.IskinStems.Add(StripCompoundExtension(fileName));
                    }

                    break;
                default:
                    // Bare .skin/.mdl — the platform is decided from content when scanned.
                    if (route.RequiresContentProbe)
                    {
                        buckets.PakSceneFiles.Add(file);
                    }
                    else if (EndsWith(fileName, ".gba"))
                    {
                        buckets.GbaCartridges.Add(file);
                    }

                    break;
            }
        }

        return buckets;
    }

    private static void AddIfNotNull(ConcurrentBag<MeshFileEntry> bag, MeshFileEntry? entry)
    {
        if (entry != null)
        {
            bag.Add(entry);
        }
    }

    /// <summary>
    ///     A bare .skin/.mdl carries no platform in its name. THAW shipped them on
    ///     PC (scene format) and PS2 (skin/MDL format) alike, so the reader is
    ///     chosen from content — the PC ones would otherwise be dropped by the PS2
    ///     reader.
    /// </summary>
    private static MeshFileEntry? ScanAmbiguousSceneFile(
        string file, string inputDir, HashSet<string>? iskinStems)
    {
        var source = new FileSystemAssetSource(file);
        var route = MeshTypeDetector.Detect(file);
        return route.Kind switch
        {
            MeshFileKind.XbxScene => ScanXbxSceneFile(source, file, inputDir),
            MeshFileKind.Ps2Scene => ScanPs2SceneFile(source, file, inputDir, iskinStems),
            _ => null
        };
    }

    private static string MakeRelativePath(string displayPath, string rootDir)
    {
        if (string.IsNullOrEmpty(rootDir))
        {
            return Path.GetFileName(displayPath);
        }

        try
        {
            return Path.GetRelativePath(rootDir, displayPath);
        }
        catch
        {
            return Path.GetFileName(displayPath);
        }
    }

    private static MeshFileEntry? ScanDdmFile(AssetSource source, string displayPath, string rootDir)
    {
        try
        {
            var ddm = DdmFile.Parse(source.ReadBytes());
            var stem = Path.GetFileNameWithoutExtension(source.EntryName);
            var companionPsxExists = source.CompanionExists(stem + ".psx");

            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = companionPsxExists ? "DDM (placed)" : "DDM",
                ObjectCount = ddm.Objects.Count,
                MeshCount = ddm.Objects.Count,
                Source = source,
                HasPlacedPsxCompanion = companionPsxExists
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     One Vicarious Visions DS model. The row's counts come from running the
    ///     display list, because a DS geometry file declares no mesh or object count
    ///     of its own — the GX pipeline is what says how much is in there.
    /// </summary>
    private static MeshFileEntry? ScanNdsGeometryFile(
        AssetSource source, string displayPath, string rootDir)
    {
        try
        {
            if (NdsLevelCatalog.ReadGeometry(source) is not { } geometry)
            {
                return null;
            }

            return new MeshFileEntry
            {
                // A cart names its models; a loose file keeps its two hex ids,
                // because the names live in code the container does not carry.
                FileName = NdsRowName(source) ?? source.EntryName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = "DS",
                ObjectCount = geometry.Joints,
                MeshCount = geometry.Groups,
                TriangleCount = geometry.Triangles,
                NdsHasClips = NdsModelCompanions.ReadClips(source, limit: 1).Count > 0,
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     A DS level's collision world. It sits in the Levels tab beside the level's
    ///     render row, because it IS that level — the surface it is skated on rather
    ///     than the surface it is drawn as.
    /// </summary>
    private static MeshFileEntry? ScanNdsCollisionFile(
        AssetSource source, string displayPath)
    {
        try
        {
            if (!NdsCollisionFile.TryParse(source.ReadBytes(), out var world))
            {
                return null;
            }

            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                // The bare entry name, so a collision row reads beside its level's
                // row rather than carrying the container path the level row omits.
                RelativePath = source.EntryName,
                Format = "DS Collision",
                // Chained rail segments and distinct gameplay volumes — the two
                // things in here that are not the surface itself.
                ObjectCount = world.Edges.Count,
                MeshCount = world.Faces.Where(f => f.IsVolume)
                    .Select(f => f.VolumeId).Distinct().Count(),
                TriangleCount = world.Faces.Count,
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    private static string? NdsRowName(AssetSource source)
    {
        if (source is not ArchiveAssetSource archive)
        {
            return null;
        }

        return NdsModelCompanions.TryReadSetIds(source, out var idA, out var idB)
            ? NdsModelNaming.For(archive.Backend.FileSystem).StemFor(idA, idB)
            : null;
    }

    internal static MeshFileEntry? ScanN64ModelFile(AssetSource source, string displayPath, string rootDir,
        string? browserName = null, string? relativePath = null, string? skaterId = null)
    {
        try
        {
            var shellData = source.ReadBytes();
            var shell = PsxN64ShellFile.Parse(shellData);
            if (shell == null)
            {
                return null;
            }

            var bank = N64ModelCompanions.TryReadRenderBank(source);
            var meshes = bank != null ? N64RenderBankFile.Parse(bank) : [];
            var renderBankId = N64ModelCompanions.TryReadRenderBankId(source);

            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = relativePath ?? MakeRelativePath(displayPath, rootDir),
                Format = "N64",
                BrowserName = browserName,
                N64SkaterId = skaterId,
                ObjectCount = shell.Objects.Count,
                MeshCount = meshes.Count,
                PsxIsSuperModel = shell.IsSuperModel,
                PsxFormatRevision = shell.FormatRevision,
                N64MaxBoundsRadius = N64ModelCompanions.TryReadMaxBoundsRadius(source) ?? 0f,
                N64HasEmbeddedAnimations =
                    N64AnimatedModelGate.TryOpen(
                        shellData, shell, bank, renderBankId, meshes) != null,
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    internal static MeshFileEntry? ScanPsxFile(AssetSource source, string displayPath, string rootDir,
        bool isRegisteredNgageLevel = false, string? browserName = null)
    {
        try
        {
            var psxFile = PsxMeshFile.Parse(source.ReadBytes());
            if (psxFile == null)
            {
                return null;
            }

            return new MeshFileEntry
            {
                FileName = source.EntryName,
                BrowserName = browserName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = "PSX",
                ObjectCount = psxFile.Objects.Count,
                MeshCount = psxFile.Meshes.Count,
                // Apocalypse's tube_obj.psx has stitched references and no animation chunk; it is a character row too.
                PsxIsSuperModel = PsxMeshSemantics.DrawsAsSuper(psxFile),
                PsxFormatRevision = psxFile.FormatRevision,
                PsxIsKnownItemsBank = PsxPowerupPlacementResolver.IsKnownApocalypseItemsBank(source.EntryName, psxFile),
                HasSupportedLevelObjectCompanion = isRegisteredNgageLevel ||
                    MeshCompanionResolver.HasSupportedLevelObjectCompanion(
                        source,
                        source.EntryName),
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    private static MeshFileEntry? ScanRwDffFile(AssetSource source, string displayPath, string rootDir)
    {
        try
        {
            var data = source.ReadBytes();
            if (!RwDffFile.IsDffFile(data))
            {
                return null;
            }

            var clump = RwDffFile.Parse(data);
            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = "RW DFF",
                ObjectCount = clump.Atomics.Length,
                MeshCount = clump.Geometries.Length,
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    internal static MeshFileEntry? ScanRwBspFile(AssetSource source, string displayPath, string rootDir)
    {
        try
        {
            var data = source.ReadBytes();
            if (!RwBspFile.IsBspFile(data))
            {
                return null;
            }

            var world = RwBspFile.Parse(data);
            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = "RW BSP",
                ObjectCount = world.Sections.Length,
                MeshCount = world.Materials.Length,
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    private static MeshFileEntry? ScanColFile(AssetSource source, string displayPath, string rootDir, CancellationToken ct)
    {
        try
        {
            if (HavokCollisionFile.IsName(source.EntryName))
            {
                var surfaces = HavokCollisionFile.Read(source, ct);
                return new MeshFileEntry
                {
                    FileName = source.EntryName,
                    FilePath = displayPath,
                    RelativePath = MakeRelativePath(displayPath, rootDir),
                    Format = HavokCollisionFile.DisplayFormat,
                    ObjectCount = surfaces.Length,
                    MeshCount = surfaces.Length,
                    Source = source
                };
            }

            var data = source.ReadBytes();
            var route = MeshTypeDetector.DetectFromBytes(source.EntryName, data, data.Length);
            if (!route.IsSupported || route.Kind != MeshFileKind.Collision)
            {
                return null;
            }

            if (NgcCollisionBindingResolver.IsCollisionName(source.EntryName))
            {
                var ngcScene = NgcColFile.Parse(data);
                if (!NgcCollisionBindingResolver.TryResolveForCollision(
                        source,
                        source.EntryName,
                        ngcScene,
                        out _,
                        out _,
                        out _))
                {
                    // NGC COL has topology but no serialized positions. Keep
                    // the GUI route fail-closed unless the exact render owner
                    // proves a compatible source-order position pool.
                    return null;
                }

                return new MeshFileEntry
                {
                    FileName = source.EntryName,
                    FilePath = displayPath,
                    RelativePath = MakeRelativePath(displayPath, rootDir),
                    Format = "COL",
                    ObjectCount = ngcScene.Objects.Length,
                    MeshCount = ngcScene.Objects.Length,
                    Source = source
                };
            }

            var scene = ColFile.Parse(data);
            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = "COL",
                ObjectCount = scene.Objects.Length,
                MeshCount = scene.Objects.Length,
                Source = source
            };
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Builds PS2 metadata from the admitted payload while retaining the original source for later work.</summary>
    /// <param name="source">The original source supplying identity and future export or preview reads.</param>
    /// <param name="displayPath">The original physical or archive-qualified display path.</param>
    /// <param name="rootDir">The root used for relative display paths.</param>
    /// <param name="iskinStems">Existing loose skinned variants used to exclude duplicate rows.</param>
    /// <param name="preparedData">The complete ambiguous-routing payload, or null to read the source normally.</param>
    /// <returns>The original PS2 row projection, or null when reading or parsing fails.</returns>
    private static MeshFileEntry? ScanPs2SceneFile(
        AssetSource source, string displayPath, string rootDir, HashSet<string>? iskinStems,
        byte[]? preparedData = null)
    {
        try
        {
            var data = preparedData ?? source.ReadBytes();
            var fileName = source.EntryName;
            var lower = fileName.ToLowerInvariant();
            var stem = StripCompoundExtension(fileName);

            Ps2SceneSubFormat subFormat;
            string format;
            int objectCount;
            int meshCount;

            if (ThawPs2SkinFile.IsPakSkin(data))
            {
                subFormat = Ps2SceneSubFormat.PakSkin;
                // The VIF fallback also admits THUG2 precompiled skins; it does
                // not establish THAW provenance or a compatible target rig.
                format = "PS2 (pre-compiled)";
                var scene = ThawPs2SkinFile.ParsePakSkin(data);
                objectCount = scene.MeshGroups.Count;
                meshCount = scene.MeshGroups.Sum(group => group.Meshes.Count);
            }
            else if (Ps2GeomFile.IsPakMdl(data))
            {
                subFormat = Ps2SceneSubFormat.PakMdl;
                format = "PS2 (THAW)";
                var scene = Ps2GeomFile.ParsePakMdl(data);
                objectCount = scene.Leaves.Count;
                meshCount = scene.Leaves.Count;
            }
            else if (ThawPs2SkinFile.IsThawPs2Skin(data, data.Length))
            {
                if (lower.EndsWith(".skin.ps2", StringComparison.OrdinalIgnoreCase) &&
                    iskinStems != null &&
                    iskinStems.Contains(stem))
                {
                    return null;
                }

                subFormat = Ps2SceneSubFormat.ThawSkin;
                format = "PS2 (THAW)";
                var scene = ThawPs2SkinFile.Parse(data);
                objectCount = scene.MeshGroups.Count;
                meshCount = scene.MeshGroups.Sum(group => group.Meshes.Count);
            }
            else if (Ps2SceneFile.IsPs2Scene(data))
            {
                subFormat = Ps2SceneSubFormat.Standard;
                format = BitConverter.ToUInt32(data, 0) switch
                {
                    3 => "PS2 (THPS4)",
                    5 => "PS2 (THUG)",
                    6 => "PS2 (THUG2)",
                    _ => "PS2 (pre-compiled)"
                };
                var scene = Ps2SceneFile.Parse(data);
                objectCount = scene.MeshGroups.Count;
                meshCount = scene.MeshGroups.Sum(group => group.Meshes.Count);
            }
            else
            {
                return null;
            }

            return new MeshFileEntry
            {
                FileName = fileName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = format,
                ObjectCount = objectCount,
                MeshCount = meshCount,
                Ps2SubFormat = subFormat,
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    internal static MeshFileEntry? ScanPs2GeomFile(AssetSource source, string displayPath, string rootDir)
    {
        try
        {
            var scene = Ps2GeomFile.Parse(source.ReadBytes());
            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = "PS2 GEOM",
                ObjectCount = scene.Leaves.Count,
                MeshCount = scene.Leaves.Count,
                Ps2SubFormat = Ps2SceneSubFormat.Geom,
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Builds scene metadata using the admitted payload and original companion-resolution source.</summary>
    /// <param name="source">The original source retained in the returned row.</param>
    /// <param name="displayPath">The original physical or archive-qualified display path.</param>
    /// <param name="rootDir">The root used for relative display paths.</param>
    /// <param name="pspCutRigMap">The existing CUT-local PSP skeleton bindings, when available.</param>
    /// <param name="pspPakRigMap">The existing PAK-local PSP skeleton bindings, when available.</param>
    /// <param name="preparedData">The complete ambiguous-routing payload, or null to read the source normally.</param>
    /// <param name="cancellationToken">Cancels original scene and companion resolution.</param>
    /// <returns>The existing scene row projection, or null when reading or parsing fails.</returns>
    internal static MeshFileEntry? ScanXbxSceneFile(
        AssetSource source,
        string displayPath,
        string rootDir,
        PspCutSkinRigResolver.Map? pspCutRigMap = null,
        PspPakSkinRigResolver.Map? pspPakRigMap = null,
        byte[]? preparedData = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var data = preparedData ?? source.ReadBytes();
            var fileName = source.EntryName;

            XbxScene scene;
            string format;
            PspLevelFile? pspLevel = null;
            PspGeMeshFile? pspMesh = null;
            var isThps4PcDat = Thps4PcDatSceneFile.IsCandidateFileName(fileName);
            var nextGenRoute = NextGenSceneAssetRouter.TryParse(fileName, data, source,
                cancellationToken: cancellationToken);
            var isThawXenSkin = nextGenRoute?.IsExactThawXenSkin == true;
            var isP8Ps3Park = nextGenRoute?.IsP8Ps3Park == true;
            var p8XenParkName = nextGenRoute?.IsP8XenRigid == true
                ? P8XenParkSource.GetDisplayName(source, cancellationToken, data)
                : null;
            var isP8XenPark = p8XenParkName is not null;
            var isProvingGroundPs3Park = nextGenRoute?.IsProvingGroundPs3Park == true;
            var isProvingGroundPs3Prop = nextGenRoute?.IsProvingGroundPs3Prop == true;
            var isProvingGroundXenPark = nextGenRoute?.IsProvingGroundXenPark == true;
            var isProvingGroundXenProp = nextGenRoute?.IsProvingGroundXenProp == true;
            var isThawXenPark = nextGenRoute?.ThawXenParkTextureBank is not null;
            var isLaterXenSkin = nextGenRoute?.IsExactLaterXenSkin == true;
            var isLaterPs3Skin = nextGenRoute?.IsExactLaterPs3Skin == true;
            if (fileName.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase))
            {
                pspLevel = PspLevelFile.Parse(data);
                scene = pspLevel.Scene;
                format = XbxSceneFormatPolicy.PspLevelFormat;
            }
            else if (isThps4PcDat)
            {
                scene = Thps4PcDatSceneFile.Parse(data);
                format = "PC (THPS4)";
            }
            else if (PspGeMeshFile.TryParse(data, out pspMesh))
            {
                scene = pspMesh!.Scene;
                format = "PSP (native GE mesh)";
            }
            else if (nextGenRoute != null)
            {
                scene = nextGenRoute.Scene;
                format = nextGenRoute.DisplayFormat;
            }
            else if (NgcSceneFile.IsNgcScene(data))
            {
                scene = NgcSceneFile.Parse(data, out var wii);
                format = wii ? XbxSceneFormatPolicy.WiiGxFormat : "GameCube (THAW)";
            }
            else if (ThawSceneFile.IsThawScene(data))
            {
                scene = ThawSceneFile.Parse(data);
                format = fileName.EndsWith(".wpc", StringComparison.OrdinalIgnoreCase)
                    ? "PC (THAW)"
                    : "Xbox (THAW)";
            }
            else if (XbxSceneFile.IsXbxScene(data))
            {
                scene = XbxSceneFile.Parse(data);
                format = fileName.EndsWith(".wpc", StringComparison.OrdinalIgnoreCase)
                    ? "PC (THUG2)"
                    : "Xbox (THUG2)";
            }
            else
            {
                return null;
            }

            var wiiZoneName = format == XbxSceneFormatPolicy.WiiGxFormat && source is ArchiveAssetSource wiiArchive
                ? MeshLevelPolicy.GetWiiZoneName(wiiArchive)
                : null;
            XbxSkeletonSelection? pspSkeletonSelection = null;
            if (pspMesh != null && source is ArchiveAssetSource pspArchiveSource)
            {
                if (pspCutRigMap != null
                    && PspCutSkinRigResolver.TryPrepare(
                        pspArchiveSource.Backend,
                        pspArchiveSource.Entry,
                        pspMesh,
                        pspCutRigMap,
                        out var cutPrepared)
                    && cutPrepared != null)
                {
                    pspSkeletonSelection = CreatePspSkeletonSelection(
                        pspArchiveSource,
                        cutPrepared.Skeleton,
                        cutPrepared.Ownership.SkeletonEntryName,
                        isAuthoredPspCut: true);
                }
                else if (pspPakRigMap != null
                         && PspPakSkinRigResolver.TryPrepare(
                             pspArchiveSource.Backend,
                             pspArchiveSource.Entry,
                             pspMesh,
                             pspPakRigMap,
                             out var pakPrepared)
                         && pakPrepared != null)
                {
                    pspSkeletonSelection = CreatePspSkeletonSelection(
                        pspArchiveSource,
                        pakPrepared.Skeleton,
                        pakPrepared.Ownership.SkeletonEntryName);
                }
            }

            return new MeshFileEntry
            {
                FileName = fileName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = format,
                ObjectCount = scene.Sectors.Length,
                MeshCount = pspLevel?.Summary.PrimitiveCount
                            ?? pspMesh?.Summary.PrimitiveCount
                            ?? (isThps4PcDat || isThawXenSkin || isThawXenPark || isP8Ps3Park || isP8XenPark ||
                                isProvingGroundPs3Park || isProvingGroundPs3Prop || isProvingGroundXenPark || isProvingGroundXenProp ||
                                isLaterXenSkin || isLaterPs3Skin || wiiZoneName is not null
                                ? scene.Sectors.Sum(static sector => sector.Meshes.Length)
                                : scene.Materials.Length),
                Source = source,
                HasSupportedLevelObjectCompanion = pspLevel is { Summary.DynamicObjectCount: > 0 }
                                                     && PspRemixLevelObjectsSource.IsCandidate(source),
                XbxHasSkinnedSectors = scene.Sectors.Any(static sector => sector.IsSkinned),
                IsThawXenSkin = isThawXenSkin,
                IsThawXenPark = isThawXenPark,
                IsWiiZoneScene = wiiZoneName is not null,
                IsP8Ps3Park = isP8Ps3Park,
                IsP8XenPark = isP8XenPark,
                IsProvingGroundPs3Park = isProvingGroundPs3Park,
                IsProvingGroundPs3Prop = isProvingGroundPs3Prop,
                IsProvingGroundXenPark = isProvingGroundXenPark,
                IsProvingGroundXenProp = isProvingGroundXenProp,
                BrowserName = nextGenRoute?.ProvingGroundXenParkName ??
                    p8XenParkName ?? nextGenRoute?.P8Ps3ParkName ?? nextGenRoute?.ProvingGroundPs3ParkName ??
                    nextGenRoute?.ProvingGroundPs3PropName ?? nextGenRoute?.ProvingGroundXenPropName ?? wiiZoneName,
                IsLaterXenSkin = isLaterXenSkin,
                IsLaterPs3Skin = isLaterPs3Skin,
                XbxSkeletonSelection = pspSkeletonSelection
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private static XbxSkeletonSelection CreatePspSkeletonSelection(
        ArchiveAssetSource source,
        Ps2Skeleton skeleton,
        string skeletonEntryName,
        bool isAuthoredPspCut = false)
    {
        // Both resolvers prove exact local ownership and compatible palette
        // ordinals before reaching here. The selection retains parsed data,
        // not a separate skeleton source or another archive handle.
        return new XbxSkeletonSelection(
            $"{source.Backend.DisplayPath}::{skeletonEntryName}",
            skeleton,
            skeletonEntryName,
            IsExactThawXen: false,
            IsExactLaterXen: false,
            IsExactLaterPs3: false,
            IsAuthoredPspCut: isAuthoredPspCut);
    }

    private static MeshFileEntry? ScanPakWorldzoneFile(AssetSource source, string displayPath, string rootDir)
    {
        try
        {
            // Byte-based so worldzone PAKs nested inside a parent archive
            // (e.g. z_bh.pak.ps2 inside DATAP.WAD) are detected the same way
            // as on-disk PAK files.
            var data = source.ReadBytes();
            if (!Ps2WorldzoneDetection.IsWorldzonePak(data))
            {
                return null;
            }

            var typed = PakArchive.GetTypedEntries(data);
            var mdlCount = typed.Count(e =>
                e.TypeHash == Ps2WorldzoneDetection.WorldzoneMdlTypeHash
                || e.TypeHash == Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash);
            var placementCount = typed.Count(e =>
                e.TypeHash == Ps2WorldzoneDetection.WorldzonePlacementTypeHash);

            return new MeshFileEntry
            {
                FileName = source.EntryName,
                FilePath = displayPath,
                RelativePath = MakeRelativePath(displayPath, rootDir),
                Format = "PS2 (THAW worldzone)",
                ObjectCount = mdlCount,
                MeshCount = placementCount,
                Ps2SubFormat = Ps2SceneSubFormat.PakWorldzone,
                Source = source
            };
        }
        catch
        {
            return null;
        }
    }

    private sealed record ArchiveScanItem(
        ArchiveAssetBackend Backend,
        ArchiveEntry Entry,
        bool IsWorldzoneProbe);

    private sealed class MeshScanFileBuckets
    {
        public List<string> ColFiles { get; } = [];
        public List<string> NavigationFiles { get; } = [];
        public List<string> DdmFiles { get; } = [];
        public HashSet<string> IskinStems { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> PakSceneFiles { get; } = [];
        public List<string> PakWorldzoneFiles { get; } = [];
        public List<string> Ps2GeomFiles { get; } = [];
        public List<string> Ps2SceneFiles { get; } = [];
        public List<string> N64ModelFiles { get; } = [];
        public List<string> N64Cartridges { get; } = [];
        public List<string> GbaLevelFiles { get; } = [];
        public List<string> ZodiacArchives { get; } = [];
        public List<string> NgageArchives { get; } = [];
        public List<string> HandsetCanvasFiles { get; } = [];
        public List<string> HandsetJarFiles { get; } = [];
        public List<string> DhjHandsetRoots { get; } = [];
        public List<string> DhjWiiCatalogs { get; } = [];
        public List<string> JamdatFiles { get; } = [];
        public List<string> Ps3ParkPackages { get; } = [];
        public List<string> Xbox360ParkPackages { get; } = [];
        public List<string> ProvingGroundXenPropPackages { get; } = [];
        public List<string> GbcFiles { get; } = [];
        public List<string> GbaModelFiles { get; } = [];
        public List<string> GbaCartridges { get; } = [];
        public List<Thps3SkaterRows.Candidate> SkaterRosters { get; } = [];
        public List<string> PsxExecutables { get; } = [];
        public List<string> ThugPs2Wads { get; } = [];
        public List<string> Thug2Profiles { get; } = [];
        public List<string> PspProject8ActorSources { get; } = [];
        public List<string> Thug2ScriptPackages { get; } = [];
        public List<string> ThawXenProfiles { get; } = [];
        public List<string> P8Profiles { get; } = [];
        public List<string> Thps3Ps2ParkSources { get; } = [];
        public List<string> NdsGeometryFiles { get; } = [];
        public List<string> NdsCartridges { get; } = [];
        public List<string> PsxFiles { get; } = [];
        public List<string> RwBspFiles { get; } = [];
        public List<string> RwDffFiles { get; } = [];
        public List<string> XbxSceneFiles { get; } = [];
    }
}
