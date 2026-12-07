// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mesh.Nds;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Browsing;
using Slfx77.Multitool.Media.Images;

namespace NeversoftMultitool;

/// <summary>Writes original named skaters with the Models gallery's pose, camera, and lighting.</summary>
internal static class ActorThumbnailExport
{
    internal static async Task<int> RunAsync(string install, string outputDirectory, int pixels,
        TextWriter output, TextWriter error, CancellationToken token)
    {
        // A selected disc or package is the sole roster source, even if a loose copy is beside it.
        var selectedFile = File.Exists(install);
        var selectedDs = selectedFile && Path.GetExtension(install).Equals(".nds", StringComparison.OrdinalIgnoreCase);
        var selectedGba = selectedFile && Path.GetExtension(install).Equals(".gba", StringComparison.OrdinalIgnoreCase);
        var selectedN64 = selectedFile && Path.GetExtension(install).Equals(".z64", StringComparison.OrdinalIgnoreCase);
        var selectedNgage = selectedFile && NgageLevelCatalog.IsArchiveName(Path.GetFileName(install));
        var selectedPsxExecutable = selectedFile && SkaterMeshCommand.FindPlayStationRoster(install) is { } executable
            ? Path.GetFullPath(executable) : null;
        var wasteland = ThawXenSkaterCatalog.Find(install, token);
        var project8 = P8SkaterCatalog.Find(install, token);
        var underground = Thug2XbxSkaterCatalog.Read(install, token);
        var ps2Shop = Thps4Ps2ShopCatalog.FindSourcePath(install);
        var remixData = PspRemixSkaterPortraits.FindData(install);
        var remixDisc = PspRemixParkPaths.FindDisc(install);
        string? selectedProfile = null;
        if (selectedDs || selectedGba || selectedN64 || selectedNgage)
        {
            selectedProfile = Path.GetFullPath(install);
        }
        else if (selectedFile)
        {
            selectedProfile = selectedPsxExecutable ?? project8?.ProfilePath ?? wasteland?.ProfilePath ?? underground?.PhysicalSource
                ?? ps2Shop ?? Thps3SkaterInstall.FindRosterPath(install) ?? remixDisc ?? (remixData is null ? null : install);
        }
        // A model file that belongs to no roster writes its own Models gallery tile.
        var modelFile = selectedFile && selectedProfile is null &&
            MeshTypeDetector.DetectByName(Path.GetFileName(install)).Kind != MeshFileKind.None;
        if (selectedFile && selectedProfile is null && !modelFile)
        {
            await error.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.Empty", install)).ConfigureAwait(false);
            return 1;
        }
        var folderPath = modelFile ? Path.GetDirectoryName(Path.GetFullPath(install))!
            : selectedProfile is null ? install : Path.GetDirectoryName(selectedProfile)!;
        if (selectedFile && !selectedDs && !selectedGba && !selectedN64 && selectedPsxExecutable is null && ps2Shop is not null &&
            Thps3SkaterRows.Classify(ps2Shop, Path.GetFileName(ps2Shop)) is { Layout: not Thps3SkaterRows.Layout.Disc } ps2Candidate)
        {
            folderPath = ps2Candidate.Installation;
        }
        await using var session = new BrowserSession();
        var folder = new FolderAssetSource(folderPath);
        await session.ReplaceAsync(folder, token).ConfigureAwait(false);
        await using var owner = new ExploreSourceLifetime(session.Current!);
        owner.ValidateScanSource(folderPath, directory: true);
        List<MeshFileEntry> rows;
        if (modelFile)
        {
            rows = MeshConverterTabFileScanner.ScanFile(new FileSystemAssetSource(Path.GetFullPath(install)), token) is { } model
                ? [model] : [];
        }
        else if (selectedDs)
        {
            rows = ReadDsSkaters(selectedProfile!, folderPath, owner, token).ToList();
        }
        else if (selectedGba)
        {
            rows = GbaMeshRows.ScanFolderCartridges([selectedProfile!], folderPath, owner, static () => { }, token,
                namedSkatersOnly: true).ToList();
        }
        else if (selectedN64)
        {
            rows = N64SkaterRows.ReadCartridge(selectedProfile!, folderPath, owner, token).ToList();
        }
        else if (selectedNgage)
        {
            rows = NgageSkaterRows.ReadFolder(selectedProfile!, folderPath, owner, token).ToList();
        }
        else if (selectedPsxExecutable is not null)
        {
            rows = [];
            var discs = new ThpsPsxInstallDiscs(owner, token);
            foreach (var skater in ThpsPsxInstall.ReadRoster(selectedPsxExecutable, token))
            {
                if (ThpsPsxSkaterRows.Resolve(folderPath, folderPath, skater, discs, token) is { } row)
                {
                    rows.Add(row);
                }
            }
        }
        else if ((remixData is not null || remixDisc is not null) &&
            RemixPortraits(remixData, remixDisc, owner, token) is { Count: > 0 } portraits)
        {
            rows = portraits;
        }
        else if (project8 is not null)
        {
            rows = project8.Entries.Select(actor => P8SkaterRows.Create(project8, actor, folderPath)).ToList();
        }
        else if (wasteland is not null)
        {
            rows = wasteland.Entries.Select(actor => ThawXenSkaterRows.Create(wasteland, actor, folderPath)).ToList();
        }
        else if (underground is not null)
        {
            rows = underground.FixedSkaters.Select(actor => Thug2XbxSkaterRows.Create(underground, actor, folderPath)).ToList();
        }
        else if (ps2Shop is not null && Thps4Ps2SkaterRows.ReadFolder(install, folderPath, owner, token) is { } ps2Rows)
        {
            rows = ps2Rows.ToList();
        }
        else if (selectedProfile is null && SpiderManCharacters(install, token) is { Count: > 0 } characters)
        {
            rows = characters;
        }
        else if (selectedProfile is null)
        {
            rows = await FindSkatersAsync(folder, folderPath, owner, token).ConfigureAwait(false);
        }
        else
        {
            // Explicit loose profiles can live outside the disc's Scripts directory.
            var candidate = Thps3SkaterRows.Classify(selectedProfile, Path.GetFileName(selectedProfile))
                ?? new Thps3SkaterRows.Candidate(selectedProfile, folderPath, Thps3SkaterRows.Layout.Loose);
            rows = Thps3SkaterRows.ScanFolder([candidate], folderPath, owner, token).ToList();
        }
        owner.CompleteScan();
        if (rows.Count == 0)
        {
            await error.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.Empty", install)).ConfigureAwait(false);
            return 1;
        }
        return await WriteRowsAsync(rows, folderPath, owner, outputDirectory, pixels, output, error, false, token)
            .ConfigureAwait(false);
    }

    /// <summary>Exports supported posed PSP portraits from one original loose or packed owner.</summary>
    internal static async Task<int> RunPosedPspAsync(string install, string outputDirectory, int pixels,
        TextWriter output, TextWriter error, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var actors = PspRemixSkaterPortraits.ReadInstall(install, token) ??
            PspProject8SkaterPortraits.ReadInstall(install, token, includePosedPortrait: true);
        var posed = actors.Where(static actor => actor.ModelOwner is not null).ToArray();
        if (posed is not [var first, ..])
        {
            await error.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.MissingPspModels", install)).ConfigureAwait(false);
            return 1;
        }
        var artOnly = actors.Where(static actor => actor.ModelOwner is null).Select(static actor => actor.Name).ToArray();
        if (artOnly.Length > 0)
        {
            await error.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.PspArtworkOnly", string.Join(", ", artOnly)))
                .ConfigureAwait(false);
        }

        var source = first.ModelOwner!;
        var folderPath = Directory.Exists(source) ? source : Path.GetDirectoryName(source)!;
        var rows = posed.Select(PspRemixSkaterRows.Create).ToArray();
        await using var session = new BrowserSession();
#pragma warning disable CA2000 // BrowserSession owns the published source; finally disposes an untransferred source.
        var folder = new FolderAssetSource(folderPath);
#pragma warning restore CA2000
        try
        {
            await session.ReplaceAsync(folder, token).ConfigureAwait(false);
        }
        finally
        {
            if (!ReferenceEquals(session.Current?.Source, folder))
            {
                await folder.DisposeAsync().ConfigureAwait(false);
            }
        }
        await using var owner = new ExploreSourceLifetime(session.Current!);
        owner.ValidateScanSource(folderPath, directory: true);
        owner.CompleteScan();
        return await WriteRowsAsync(rows, folderPath, owner, outputDirectory, pixels, output, error, true, token)
            .ConfigureAwait(false);
    }

    private static async Task<int> WriteRowsAsync(IReadOnlyList<MeshFileEntry> rows, string folderPath,
        ExploreSourceLifetime owner, string outputDirectory, int pixels, TextWriter output, TextWriter error,
        bool posedPsp, CancellationToken token)
    {
        var names = rows.ToDictionary(row => row.FilePath,
            row => posedPsp ? PreferredStem(row) + "-portrait" : PreferredStem(row), StringComparer.Ordinal);
        var destinations = MeshOutputPathPlanner.Plan(rows.Select(row => row.FilePath).ToArray(), file => names[file], folderPath);
        var paths = destinations.Select(destination =>
            Path.Combine(outputDirectory, destination.Subdirectory, destination.Stem + ".png")).ToArray();
        if (posedPsp && paths.FirstOrDefault(path => File.Exists(path) || Directory.Exists(path)) is { } existing)
        {
            await error.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.ExistingRenderedPortrait", existing)).ConfigureAwait(false);
            return 1;
        }
        await using var gallery = new MeshBrowserThumbnailProducer(null);
        var written = 0;
        for (var index = 0; index < rows.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[index];
            row.SourceLifetime = owner;
            var result = posedPsp ? gallery.ProducePosedPspPortrait(row, pixels, token) : gallery.Produce(row, pixels, token);
            if (result.Image is not { } image)
            {
                var reason = result.Diagnostics is [var first, ..]
                    ? first.Resolve(CliHelp.Catalog)
                    : CliHelp.Get("Models.Thumbnail.UnsupportedFormat");
                await error.WriteLineAsync($"{row.FileName}: {reason}").ConfigureAwait(false);
                continue;
            }
            var path = paths[index];
            await PngExporter.SavePngAsync(image, path, overwrite: !posedPsp, cancellationToken: token).ConfigureAwait(false);
            await output.WriteLineAsync(path).ConfigureAwait(false);
            written++;
        }
        await output.WriteLineAsync(CliHelp.Format("CLI.ActorThumbnails.Summary", written, rows.Count)).ConfigureAwait(false);
        return written == rows.Count ? 0 : 1;
    }

    /// <summary>Rows for the characters the Spider-Man character viewer names, read from an extracted disc.</summary>
    /// <param name="install">The folder holding the boot file, or its CD folder.</param>
    /// <param name="token">Cancels between characters.</param>
    /// <returns>One row per named character whose model file is present; empty for any other folder.</returns>
    private static List<MeshFileEntry> SpiderManCharacters(string install, CancellationToken token)
    {
        var selected = new DirectoryInfo(install);
        var root = selected.Name.Equals("CD", StringComparison.OrdinalIgnoreCase) && selected.Parent is { } parent
            ? parent.FullName : install;
        var rows = new List<MeshFileEntry>();
        foreach (var model in PsxSpiderManCharacterModels.ReadLoose(root, token))
        {
            token.ThrowIfCancellationRequested();
            if (model.Source.FileSystemPath is { } path &&
                MeshConverterTabFileScanner.ScanPsxFile(model.Source, path, install) is { IsPsx: true, PsxIsSuperModel: true } row)
            {
                row.PsxCharacterBio = model.Identity;
                rows.Add(row);
            }
        }
        return rows;
    }

    private static string PreferredStem(MeshFileEntry row)
    {
        if (row.SelectArtworkId is { } artworkId)
        {
            return artworkId;
        }
        var fileName = row.PsxSkater?.GameplayFile ?? PsxSkaterSelectPose.GetGameplayFileName(row.FileName) ?? row.FileName;
        return row.NdsSkater?.Id ?? row.N64SkaterId ?? row.NamedSkaterId ?? MeshTypeDetector.GetStem(fileName);
    }

    private static List<MeshFileEntry> RemixPortraits(string? data, string? disc,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        var actors = data is null ? [] : PspRemixSkaterPortraits.ReadFolder(data, token);
        if (actors.Count == 0 && disc is not null &&
            owner.OpenFolderArchive(disc, token, ".wad", ArchiveAssetType.Wad) is { } wad)
        {
            actors = PspRemixSkaterPortraits.ReadArchive(wad, token);
        }
        return actors.Select(PspRemixSkaterRows.Create).ToList();
    }

    private static async Task<List<MeshFileEntry>> FindSkatersAsync(FolderAssetSource folder, string install,
        ExploreSourceLifetime owner, CancellationToken token)
    {
        var rows = new List<MeshFileEntry>();
        var profiles = new List<Thps3SkaterRows.Candidate>();
        var undergroundSources = new List<string>();
        var wastelandSources = new List<string>();
        var project8Sources = new List<string>();
        var project8PspSources = new List<string>();
        var cartridges = new List<string>();
        var playstation = new Dictionary<string, AssetSource>(folder.PathComparer);
        var discs = new List<string>();
        var laterPsxExecutables = new List<string>();
        await foreach (var file in folder.EnumerateAsync(cancellationToken: token).ConfigureAwait(false))
        {
            var path = Path.Combine(install, file.Reference.Path);
            var name = Path.GetFileName(path);
            if (name.EndsWith(".gbc", StringComparison.OrdinalIgnoreCase))
            {
                rows.AddRange(SkaterSelectArtwork.GbcRows(new FileSystemAssetSource(path), token));
                continue;
            }
            if (name.EndsWith(".nds", StringComparison.OrdinalIgnoreCase))
            {
                rows.AddRange(ReadDsSkaters(path, install, owner, token));
                continue;
            }
            if (name.EndsWith(".z64", StringComparison.OrdinalIgnoreCase))
            {
                rows.AddRange(N64SkaterRows.ReadCartridge(path, install, owner, token));
                continue;
            }
            if (NgageLevelCatalog.IsArchiveName(name))
            {
                rows.AddRange(NgageSkaterRows.ReadFolder(path, install, owner, token));
                continue;
            }
            if (name.Equals("qb.pak.xen", StringComparison.OrdinalIgnoreCase))
            {
                wastelandSources.Add(path);
            }
            if (P8SkaterRows.IsProfilePackage(name))
            {
                project8Sources.Add(path);
            }
            if (PspProject8SkaterPortraits.IsInstallMarker(name))
            {
                project8PspSources.Add(path);
            }
            if (Thug2XbxSkaterRows.IsPackage(path) || Thug2XbxSkaterRows.IsLooseProfile(path, name))
            {
                undergroundSources.Add(path);
            }
            else if (Thps3SkaterRows.Classify(path, name) is { } profile)
            {
                profiles.Add(profile);
            }
            // THPS1 has separate gameplay and self-contained menu banks. Its existing disc selection
            // chooses one complete original per actor before the scanner attaches the executable's roster row.
            else if (ThpsPsxRoster.IsExecutable(name) && !name.Equals(ThpsPsxRoster.Thps1ExecutableName, StringComparison.OrdinalIgnoreCase))
                laterPsxExecutables.Add(path);
            else if (name.Equals("CD.WAD", StringComparison.OrdinalIgnoreCase)) discs.Add(path);
            else if (name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase) &&
                     PsxSkaterSelectPose.GetGameplayFileName(name) is { } gameFile)
            {
                // Two banks can represent the same actor. Prefer the gameplay outfit and borrow its menu pose.
                var canonical = Path.Combine(Path.GetDirectoryName(path)!, gameFile);
                var source = new FileSystemAssetSource(path);
                if (name.Equals(gameFile, StringComparison.OrdinalIgnoreCase)) playstation[canonical] = source;
                else playstation.TryAdd(canonical, source);
            }
            else if (name.EndsWith(".gba", StringComparison.OrdinalIgnoreCase))
            {
                var kind = MeshTypeDetector.DetectByName(name).Kind;
                if (kind == MeshFileKind.None) cartridges.Add(path);
                else if (kind == MeshFileKind.GbaModel && file.Length is { } length && GbaMeshRows.IsRosterRecord(length) &&
                         GbaMeshRows.TryCreate(new FileSystemAssetSource(path), kind, path, file.Reference.Path) is { } row)
                    rows.Add(row);
            }
        }
        var rosterRoots = laterPsxExecutables.Select(exe => Path.GetDirectoryName(exe)!).ToHashSet(folder.PathComparer);
        var selected = new DirectoryInfo(install);
        if (selected.Name.Equals("CD", StringComparison.OrdinalIgnoreCase) && selected.Parent is { } parent &&
            ThpsPsxInstall.FindExecutable(parent.FullName) is { } parentExecutable &&
            !Path.GetFileName(parentExecutable).Equals(ThpsPsxRoster.Thps1ExecutableName, StringComparison.OrdinalIgnoreCase))
            rosterRoots.Add(parent.FullName);
        foreach (var path in discs)
        {
            if (rosterRoots.Contains(Path.GetDirectoryName(path)!)) continue;
            if (owner.OpenFolderArchive(path, token, ".wad", ArchiveAssetType.Wad) is { } disc)
                PsxSkaterSelectPose.SelectDiscSources(disc, playstation, token);
        }
        foreach (var source in playstation.Values)
        {
            token.ThrowIfCancellationRequested();
            // Later games can reuse THPS1 filenames. Their executable determines which actors are selectable.
            if (source.FileSystemPath is { } loose && new FileInfo(loose).Directory is { } directory &&
                (rosterRoots.Contains(directory.FullName) || directory.Name.Equals("CD", StringComparison.OrdinalIgnoreCase) &&
                 directory.Parent is { } discRoot && rosterRoots.Contains(discRoot.FullName))) continue;
            if (MeshConverterTabFileScanner.ScanPsxFile(source, source.DisplayName,
                    source.FileSystemPath is null ? string.Empty : install) is not { } row ||
                !PsxSkaterPreview.IsCandidate(row)) continue;
            if (source is FileSystemAssetSource) ThpsPsxSkaterRows.ApplySingle(row, token);
            rows.Add(row);
        }
        foreach (var discRows in rows.Where(row => row.Source is ArchiveAssetSource)
                     .GroupBy(row => ((ArchiveAssetSource)row.Source).Backend))
            ThpsPsxSkaterRows.ApplyDisc(discRows.Key, discRows, token);
        rows.AddRange(GbaMeshRows.ScanFolderCartridges(cartridges, install, owner, static () => { }, token, namedSkatersOnly: true));
        rows.AddRange(Thug2XbxSkaterRows.Scan(undergroundSources, install, token));
        rows.AddRange(PspRemixSkaterRows.Scan(undergroundSources.Concat(project8PspSources), token));
        rows.AddRange(ThawXenSkaterRows.Scan(wastelandSources, install, token));
        rows.AddRange(P8SkaterRows.Scan(project8Sources, install, token));
        rows.AddRange(Thps3SkaterRows.ScanFolder(profiles, install, owner, token));
        if (rosterRoots.Count > 0)
            ThpsPsxSkaterRows.AddFolder(install, laterPsxExecutables, new ThpsPsxInstallDiscs(owner, token), rows, token);
        rows.Sort((left, right) => StringComparer.Ordinal.Compare(left.FilePath, right.FilePath));
        return rows;
    }

    private static IEnumerable<MeshFileEntry> ReadDsSkaters(string path, string folder, ExploreSourceLifetime owner,
        CancellationToken token)
    {
        if (owner.OpenFolderArchive(path, token, ".nds", ArchiveAssetType.Nds) is not { } cart)
            yield break;
        foreach (var actor in NdsSkaterCatalog.ReadCartridge(cart, owner, token))
        {
            token.ThrowIfCancellationRequested();
            if (NdsSkaterRows.Create(actor, folder) is { } row)
                yield return row;
        }
    }
}
