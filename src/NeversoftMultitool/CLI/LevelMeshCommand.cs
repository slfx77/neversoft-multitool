// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.CLI;

internal static class LevelMeshCommand
{
    internal sealed record ExportOptions(string Directory, string? Format, string? BlenderHelper,
        bool IncludeLevelObjects, bool IncludeCollisionOverlay);

    internal sealed record Park(string Name, string Stem, string FileName, bool Network)
    {
        public AssetSource? Scene { get; }
        public Thug2XbxPackedParkCatalog.Park? Package { get; }
        public Thps3Ps2ParkCatalog.Asset? RenderWareScene { get; }
        public PspRemixParkCatalog.Park? Psp { get; }

        public Park(PspRemixParkCatalog.Park park)
            : this(park.Name, park.LevelStem, park.Main.EntryName, park.IsNetworkVariant) => Psp = park;

        public Park(string name, string stem, AssetSource scene, bool network = false)
            : this(name, stem, scene.EntryName, network) => Scene = scene;

        public Park(Thug2XbxPackedParkCatalog.Park package)
            : this(package.Name, package.LevelStem, Path.GetFileName(package.SceneMemberPath), false)
            => Package = package;

        public Park(Thps3Ps2ParkCatalog.Park park)
            : this(park.Name, park.LevelStem, Path.GetFileName(park.Main.MemberPath ?? park.Main.OwnerPath), false)
            => RenderWareScene = park.Main;
    }

    internal static Command Create()
    {
        var catalog = CliHelp.Catalog;
        var install = new Argument<string>("install") { Description = CliHelp.Get("CLI.MeshLevel.Install") };
        var name = new Argument<string?>("park")
        {
            Arity = ArgumentArity.ZeroOrOne,
            Description = CliHelp.Get("CLI.MeshLevel.Park")
        };
        var output = new Option<string>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.MeshCommand.Create.outputOption.Help"),
            DefaultValueFactory = _ => "TestOutput"
        };
        var format = MeshExportCliOptions.CreateFormatOption();
        var blender = MeshExportCliOptions.CreateBlenderHelperOption();
        var terrainOnly = new Option<bool>("--no-level-objects") { Description = CliHelp.Get("CLI.MeshLevel.TerrainOnly") };
        var collision = MeshExportCliOptions.CreateCollisionOverlayOption();
        var command = new Command("level", CliHelp.Get("CLI.MeshLevel.Help"))
        {
            install, name, output, format, blender, terrainOnly, collision
        };
        command.SetAction((parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            var options = new ExportOptions(parsed.GetValue(output)!, parsed.GetValue(format), parsed.GetValue(blender),
                !parsed.GetValue(terrainOnly), parsed.GetValue(collision));
            return Task.FromResult(Run(parsed.GetValue(install)!, parsed.GetValue(name), options, parsed.InvocationConfiguration, token));
        });
        return command;
    }

    private static int Run(string input, string? name, ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        try
        {
            var path = Path.GetFullPath(input);
            if (Ps3ParkCommand.TryExport(path, name, options, invocation, token))
            {
                return 0;
            }
            if (P8XenParkCommand.TryExport(path, name, options, invocation, token))
            {
                return 0;
            }
            if (ProvingGroundXenParkSource.TryOpen(path, token) is { } lounge)
            {
                RunOwnedNamed(lounge.Backend.FileSystem, new(ProvingGroundXenParkSource.Name, ProvingGroundXenParkSource.Zone, lounge),
                    name, options, invocation, token);
                return 0;
            }
            if (TryRunPsp(path, name, options, invocation, token))
            {
                return 0;
            }
            if (NgageLevelExportCommand.TryRun(path, name, options, invocation, token))
            {
                return 0;
            }
            if (NdsLevelExportCommand.TryRun(path, name, options, invocation, token))
            {
                return 0;
            }
            if (DhjLevelExportCommand.TryRun(path, name, options, invocation, token))
            {
                return 0;
            }
            if (FindXbxParks(path, token) is { } parks)
            {
                RunNamed(parks, ModelSourceKind.XbxScene, name, options, invocation, token);
            }
            else if (FindThps3Ps2Parks(path, token) is { } renderWareParks)
            {
                RunNamed(renderWareParks, ModelSourceKind.RenderWareBsp, name, options, invocation, token);
            }
            else if (!TryRunPs2(path, name, options, invocation, token))
            {
                RunPlayStation(path, name, options, invocation, token);
            }
            return 0;
        }
        catch (Exception error) when (!MeshExportCliOptions.HasPendingRetirement(error) &&
            error is IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
                or ArgumentException or InvalidOperationException or FormatException)
        {
            invocation.Error.WriteLine(error.Message);
            return 1;
        }
    }

    internal static Park[]? FindXbxParks(string input, CancellationToken token)
    {
        if (Thps4PcParkCatalog.FindManifest(input) is { } thps4)
        {
            return Thps4PcParkCatalog.Read(thps4, token).Select(row =>
                new Park(row.Name, row.LevelStem, new FileSystemAssetSource(row.ScenePath))).ToArray();
        }
        return FindThug2Parks(input, token);
    }

    /// <summary>Resolves the same loose or packed retail selection for native rendering and ordinary export.</summary>
    private static Park[]? FindThug2Parks(string input, CancellationToken token)
    {
        var manifest = Thug2XbxParkCatalog.FindManifest(input);
        var loose = manifest == null ? [] : Thug2XbxParkCatalog.Read(manifest, token);
        var stems = loose.Select(row => row.LevelStem).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var packed = Thug2XbxPackedParkCatalog.Read(input, stems, token);
        if (manifest == null && packed.Count == 0)
        {
            return null;
        }
        return loose.Select(row => (row.MenuIndex, Park: new Park(row.Name, row.LevelStem,
                new FileSystemAssetSource(row.ScenePath), row.IsNetworkVariant)))
            .Concat(packed.Select(row => (row.MenuIndex, Park: new Park(row))))
            .OrderBy(item => item.MenuIndex).ThenBy(item => item.Park.Network).Select(item => item.Park).ToArray();
    }

    private static bool TryRunPsp(string path, string? name, ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        ArchiveAssetBackend? archive = null;
        try
        {
            var parks = FindPspParks(path, token, out archive, name);
            if (parks.Length == 0)
            {
                return false;
            }
            RunNamed(parks, ModelSourceKind.XbxScene, name, options, invocation, token);
            return true;
        }
        catch (Exception failure) when (archive != null && MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, archive.FileSystem);
            archive = null;
            throw;
        }
        finally
        {
            archive?.FileSystem.Dispose();
        }
    }

    /// <summary>Returns the common export/render menu. The caller owns the original WAD, including on failed discovery.</summary>
    internal static Park[] FindPspParks(string path, CancellationToken token, out ArchiveAssetBackend? archive,
        string? selector = null)
    {
        archive = null;
        var includeNetwork = selector?.EndsWith("_net", StringComparison.OrdinalIgnoreCase) == true ||
            path.EndsWith("_net" + PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase) && File.Exists(path);
        var loose = PspRemixParkCatalog.ReadLoose(path, includeNetwork, token);
        if (loose.Count > 0 && File.Exists(path) && path.EndsWith(PspLevelFile.Suffix, StringComparison.OrdinalIgnoreCase))
        {
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var selected = Path.GetFullPath(path);
            var matches = PspRemixParkCatalog.WithNetworkVariants(loose)
                .Where(row => selected.Equals(row.Main.FileSystemPath, comparison)).ToArray();
            if (matches.Length == 0)
            {
                throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.SceneRequiresMain"));
            }
            return matches.Select(row => new Park(row)).ToArray();
        }
        IReadOnlyList<PspRemixParkCatalog.Park> packed = [];
        if (PspRemixParkCatalog.FindDisc(path) is { } disc)
        {
            try
            {
                archive = MeshExportCliOptions.ExecuteWithInputRetirement(() => ArchiveAssetBackend.TryOpen(disc));
                if (archive is { } selected)
                {
                    packed = MeshExportCliOptions.ExecuteWithInputRetirement(() => PspRemixParkCatalog.ReadArchive(selected, includeNetwork, token));
                }
            }
            catch (Exception error) when (loose.Count > 0 && !MeshExportCliOptions.HasPendingRetirement(error) &&
                                          ThugPs2ParkCatalog.IsOptionalWadFailure(error))
            {
                token.ThrowIfCancellationRequested();
            }
        }
        return PspRemixParkCatalog.WithNetworkVariants(loose.Concat(packed)).GroupBy(row => row.Game)
            .SelectMany(game => game.DistinctBy(row => row.LevelStem, StringComparer.OrdinalIgnoreCase))
            .OrderBy(row => row.MenuIndex).Select(row => new Park(row)).ToArray();
    }

    private static bool TryRunPs2(string path, string? name, ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        var loose = ThugPs2ParkCatalog.ReadLoose(path, out var manifest, token);
        ArchiveAssetBackend? archive = null;
        try
        {
            var packed = ReadPs2Disc(path, manifest, loose.Count > 0, token, out archive);
            if (packed.Count == 0 && loose.Count == 0) return false;
            // Explicit manifest, extracted directory and archive selections stay within their own source.
            var looseStems = loose.Select(row => row.LevelStem).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var parks = loose.Concat(packed.Where(row => !looseStems.Contains(row.LevelStem)))
                .OrderBy(row => row.MenuIndex).ThenBy(row => row.IsNetworkVariant)
                .Select(row => new Park(row.Name, row.LevelStem, row.Scene, row.IsNetworkVariant)).ToArray();
            RunNamed(parks, ModelSourceKind.Ps2Geom, name, options, invocation, token);
            return true;
        }
        catch (Exception failure) when (archive != null && MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, archive.FileSystem);
            archive = null;
            throw;
        }
        finally
        {
            archive?.FileSystem.Dispose();
        }
    }

    internal static Park[]? FindThps3Ps2Parks(string path, CancellationToken token)
    {
        var authoredCount = 0;
        var loose = MeshExportCliOptions.ExecuteWithInputRetirement(() =>
            Thps3Ps2ParkCatalog.ReadLoose(path, out authoredCount, token));
        if (loose.Count != 0 && loose.Count == authoredCount && loose.All(park => park.HasTextureDictionaries))
        {
            return loose.Select(park => new Park(park)).ToArray();
        }
        var wad = Thps3Ps2ParkCatalog.FindDisc(path);
        if (wad is null && loose.Count == 0)
        {
            return null;
        }

        IReadOnlyList<Thps3Ps2ParkCatalog.Park> packed = [];
        if (wad != null)
        {
            ArchiveAssetBackend? archive = null;
            try
            {
                archive = MeshExportCliOptions.ExecuteWithInputRetirement(() => ArchiveAssetBackend.TryOpen(wad));
                if (archive != null)
                {
                    packed = MeshExportCliOptions.ExecuteWithInputRetirement(() => Thps3Ps2ParkCatalog.ReadArchive(archive, token));
                }
            }
            catch (Exception failure) when (archive != null && MeshExportCliOptions.HasPendingRetirement(failure))
            {
                MeshExportCliOptions.RetainSourceBehindPending(failure, archive.FileSystem);
                archive = null;
                throw;
            }
            catch (Exception error) when (loose.Count != 0 && !MeshExportCliOptions.HasPendingRetirement(error)
                && ThugPs2ParkCatalog.IsOptionalWadFailure(error))
            {
                token.ThrowIfCancellationRequested();
            }
            finally
            {
                archive?.FileSystem.Dispose();
            }
        }
        return loose.Concat(packed).GroupBy(park => park.LevelStem, StringComparer.OrdinalIgnoreCase)
            .Select(candidates => candidates.FirstOrDefault(park => park.HasTextureDictionaries) ?? candidates.First())
            .OrderBy(park => park.MenuIndex).Select(park => new Park(park)).ToArray();
    }

    private static IReadOnlyList<ThugPs2ParkCatalog.Park> ReadPs2Disc(string path, string? manifest, bool hasLoose,
        CancellationToken token, out ArchiveAssetBackend? archive)
    {
        archive = null;
        token.ThrowIfCancellationRequested();
        try
        {
            var wad = ThugPs2ParkCatalog.FindDisc(path, manifest);
            if (wad is null) return [];
            archive = ArchiveAssetBackend.TryOpen(wad);
            var packed = archive is null ? [] : ThugPs2ParkCatalog.ReadArchive(archive, token);
            if (ThugPs2ParkCatalog.IsDiscPath(path) && packed.Count == 0) throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
            return packed;
        }
        catch (Exception error) when (hasLoose && ThugPs2ParkCatalog.IsOptionalWadFailure(error))
        {
            // The original loose scenes are independent of a damaged or inaccessible sibling disc.
            token.ThrowIfCancellationRequested();
            return [];
        }
    }

    internal static void RunOwnedNamed(IDisposable owner, Park row, string? name, ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        IDisposable? retained = owner;
        try
        {
            RunNamed([row], ModelSourceKind.XbxScene, name, options, invocation, token);
        }
        catch (Exception failure) when (MeshExportCliOptions.HasPendingRetirement(failure))
        {
            MeshExportCliOptions.RetainSourceBehindPending(failure, owner);
            retained = null;
            throw;
        }
        finally
        {
            retained?.Dispose();
        }
    }

    internal static void RunNamed(Park[] levels, ModelSourceKind kind, string? name,
        ExportOptions options, InvocationConfiguration invocation, CancellationToken token,
        IReadOnlyList<string?>? protectedSources = null)
    {
        if (levels.Length == 0)
        {
            throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
        }
        if (name is null)
        {
            foreach (var level in levels)
                invocation.Output.WriteLine($"{level.Name}\t{level.Stem}\t{level.FileName}");
            return;
        }

        var selected = ParseFormat(options.Format);
        var park = SelectPark(levels, name);
        WithScene(park, token, scene => Export(new MeshImportRequest
        {
            Source = scene,
            FileName = scene.EntryName,
            SourceKind = kind,
            OutputStem = park.Stem,
            IncludeLevelObjects = options.IncludeLevelObjects,
            IncludeCollisionOverlay = options.IncludeCollisionOverlay,
            CancellationToken = token
        }, options.Directory, selected, options.BlenderHelper, invocation, token, protectedSources));
    }

    /// <summary>Retains the selected scene's exact archive chain through the callback and any failed retirement.</summary>
    internal static void WithScene(Park park, CancellationToken token, Action<AssetSource> read)
    {
        ArchiveAssetBackend? backend = null;
        ArchiveAssetBackend? nested = null;
        try
        {
            var scene = park.Psp is { } psp ? PspRemixParkCatalog.ResolveMain(psp, token) : park.Scene;
            if (park.Package is { } package)
            {
                backend = ArchiveAssetBackend.TryOpen(package.ScenePackagePath);
                scene = backend == null ? null : Thug2XbxPackedParkCatalog.FindMain(package, backend, token);
            }
            else if (park.RenderWareScene is { } main)
            {
                if (main.MemberPath != null)
                {
                    backend = MeshExportCliOptions.ExecuteWithInputRetirement(() => ArchiveAssetBackend.TryOpen(main.OwnerPath));
                }
                scene = MeshExportCliOptions.ExecuteWithInputRetirement(() => Thps3Ps2ParkCatalog.Resolve(main,
                    backend, (parent, entry, cancellation) => nested = parent.TryOpenNested(entry, cancellation), token));
            }
            if (scene is null)
            {
                throw new FileNotFoundException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", park.FileName));
            }
            read(scene);
        }
        catch (Exception failure) when (backend != null && MeshExportCliOptions.HasPendingRetirement(failure))
        {
            if (nested != null)
            {
                MeshExportCliOptions.RetainSourceBehindPending(failure, nested.FileSystem);
            }
            MeshExportCliOptions.RetainSourceBehindPending(failure, backend.FileSystem);
            nested = null;
            backend = null;
            throw;
        }
        finally
        {
            nested?.FileSystem.Dispose();
            backend?.FileSystem.Dispose();
        }
    }

    /// <summary>Selects an exact selector or the ordinary variant of an unambiguous original display name.</summary>
    internal static Park SelectPark(IReadOnlyList<Park> levels, string name)
    {
        var exact = levels.Where(row => row.Stem.Equals(name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (exact.Length > 1)
        {
            throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Ambiguous", name, string.Join(", ", exact.Select(row => row.Stem))));
        }
        var park = exact.FirstOrDefault();
        if (park is null)
        {
            var matches = levels.Where(row => row.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 0)
            {
                throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name));
            }
            var ordinary = matches.Where(row => !row.Network).ToArray();
            var candidates = ordinary.Length > 0 ? ordinary : matches;
            if (candidates.Length > 1)
            {
                throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Ambiguous", name,
                    string.Join(", ", matches.Select(row => row.Stem))));
            }
            park = candidates[0];
        }
        return park;
    }

    private static void RunPlayStation(string path, string? name, ExportOptions options,
        InvocationConfiguration invocation, CancellationToken token)
    {
        var executable = Directory.Exists(path) ? ThpsPsxLevelInstall.FindExecutable(path) : path;
        if (executable is null || !File.Exists(executable))
            throw new FileNotFoundException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
        var levels = ThpsPsxLevelInstall.ReadCatalog(executable, token);
        if (levels.Count == 0) throw new InvalidDataException(CliHelp.Get("CLI.MeshLevel.MissingCatalog"));
        if (name is null)
        {
            foreach (var level in levels)
                invocation.Output.WriteLine($"{level.Name}\t{level.Location}\t{level.GeometryFile}");
            return;
        }
        var selected = ParseFormat(options.Format);
        var park = levels.FirstOrDefault(row => row.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileNameWithoutExtension(row.GeometryFile).Equals(name, StringComparison.OrdinalIgnoreCase));
        if (park is null) throw new InvalidDataException(CliHelp.Format("CLI.MeshLevel.Unknown", name));
        var directory = Path.GetDirectoryName(executable)!;
        var loose = ThpsPsxLevelInstall.FindLoose(directory, park);
        var disc = loose is null && FileSystemAssetSource.FindRelativeFile(directory, ThpsPsxLevelInstall.DiscName) is { } wad
            ? ArchiveAssetBackend.TryOpen(wad) : null;
        using var owner = disc?.FileSystem;
        AssetSource source = loose is not null ? new FileSystemAssetSource(loose)
            : ThpsPsxLevelInstall.FindMember(disc, park)
                ?? throw new FileNotFoundException(CliHelp.Format("CLI.MeshLevel.MissingGeometry", park.GeometryFile));
        Export(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            SourceKind = ModelSourceKind.Psx,
            ThpsPsxLevel = park,
            OutputStem = Path.GetFileNameWithoutExtension(park.GeometryFile),
            IncludeLevelObjects = options.IncludeLevelObjects,
            IncludeCollisionOverlay = options.IncludeCollisionOverlay,
            CancellationToken = token
        }, options.Directory, selected, options.BlenderHelper, invocation, token);
    }

    private static MeshOutputFormat ParseFormat(string? format)
    {
        if (!MeshExportCliOptions.TryParseFormat(format, out var selected))
            throw new ArgumentException(CliHelp.Get("CLI.MeshSkater.Format"));
        return selected;
    }

    private static void Export(MeshImportRequest request, string output, MeshOutputFormat format, string? blender,
        InvocationConfiguration invocation, CancellationToken token, IReadOnlyList<string?>? protectedSources = null)
    {
        MeshExportCliOptions.ExportRequest(request, output, format, blender, token, protectedSourcePaths: protectedSources, onPublished: result =>
        {
            foreach (var file in result.OutputPaths) invocation.Output.WriteLine(file);
            foreach (var warning in result.Warnings) invocation.Error.WriteLine(warning);
        });
    }
}
