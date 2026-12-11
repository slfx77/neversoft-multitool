using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.CLI;

/// <summary>Captures the original Foundry terrain and startup objects on the portable PS2 rasterizer.</summary>
internal static class FoundryCaptureCommand
{
    internal static LevelMeshCommand.Park? Select(MeshRenderOptions options, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (options.LevelName is null && !options.Input.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var path = Path.GetFullPath(options.Input);
        if (path.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase))
        {
            if (!Thps3Ps2LevelManifest.TryResolve(path, out var loose) || loose is null ||
                !RenderWareBspNativeSource.IsFoundryLoad(loose.ManifestEntry.LevelAssetPath, loose.ManifestEntry.SkyAssetPath))
            {
                return null;
            }
            var park = new LevelMeshCommand.Park(loose.ManifestEntry.DisplayName, Path.GetFileNameWithoutExtension(path),
                new FileSystemAssetSource(path));
            return options.LevelName is { } selector ? LevelMeshCommand.SelectPark([park], selector) : park;
        }
        if (options.LevelName is not { } level ||
            (!Directory.Exists(path) && !Path.GetFileName(path).Equals(Thps3Ps2ParkPaths.Disc, StringComparison.OrdinalIgnoreCase)) ||
            LevelMeshCommand.FindThps3Ps2Parks(path, token) is not { Length: > 0 } parks)
        {
            return null;
        }

        var selected = LevelMeshCommand.SelectPark(parks, level);
        if (!selected.Stem.Equals("Foun", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("Native THPS3 PS2 capture currently supports Foundry only.");
        }
        return selected;
    }

    internal static void Render(LevelMeshCommand.Park park, MeshRenderOptions options, Action<string> publish,
        CancellationToken token)
    {
        if (options.IncludeCollisionOverlay)
        {
            throw new ArgumentException(MeshRenderCommand.CollisionOverlayRequiresConsoleHavokPark);
        }
        if (options.EntryPath is not null || options.SkaterId is not null || options.AnimationPath is not null ||
            options.TexturePath is not null || options.DdxPath is not null || options.DdmTexturePath is not null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.ParkOwnsInputs"));
        }
        if (options.WorldzoneTime is not null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneTimeOnly"));
        }
        MeshRenderPerspective.ValidateFraming(options);
        if (!string.IsNullOrWhiteSpace(options.Preset) && !options.ObjectReview)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.UnknownPresetSupportedObjectReview"));
        }
        var seconds = options.AnimationTimeSeconds ?? 0;
        var milliseconds = Math.Round(seconds * 1000d, MidpointRounding.AwayFromZero);
        if (!float.IsFinite(seconds) || seconds < 0 || milliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "Foundry --time must fit a nonnegative signed 32-bit millisecond clock.");
        }
        var camera = GetCamera(options);
        var input = Path.GetFullPath(options.Input);
        var directory = options.Output is { } output ? Path.GetFullPath(output) :
            Directory.Exists(input) ? input : Path.GetDirectoryName(input)!;
        LevelMeshCommand.WithScene(park, token, source =>
        {
            var document = MeshExportCliOptions.ExecuteWithInputRetirement(() => RwBspModelParser.Parse(new MeshImportRequest
            {
                Source = source,
                SourceKind = ModelSourceKind.RenderWareBsp,
                FileName = source.EntryName,
                OutputStem = park.Stem,
                IncludeLevelObjects = options.IncludeLevelObjects,
                CancellationToken = token
            }));
            if (!RwBspNativeScene.TryPrepare(document, source.DisplayName, out var prepared, out var reason, token))
            {
                throw new InvalidDataException(reason);
            }
            var scene = new RwBspGpuScene(prepared, token);
            var nodes = document.NativeMetadata.OfType<Thps3Ps2LevelCompositionMetadata>().Single().NodeArrayAssetPath;
            var protectedInputs = ProtectedInputs(park, source, input, nodes, prepared.StartupDraws.Count > 0, token);
            RwBspPngCapture.Write(scene, directory, park.Stem, protectedInputs,
                options.Size, options.Azimuth, options.Elevation, options.ObjectReview, publish, token, camera, (int)milliseconds);
        });
    }

    private static RwBspRasterCamera? GetCamera(MeshRenderOptions options)
    {
        if (!options.HasCamera)
        {
            return null;
        }
        if (options.HasCameraAngles)
        {
            var pose = MeshRenderPerspective.ParseClipboardPose(options);
            return RwBspRasterCamera.FromViewPose(pose, options.CameraAspect);
        }
        var camera = MeshRenderPerspective.Parse(options);
        return RwBspRasterCamera.FromLookAt(camera.Eye, camera.Target, camera.Up, camera.Fov, camera.Aspect,
            camera.Width, camera.Height);
    }

    private static List<string?> ProtectedInputs(LevelMeshCommand.Park park, AssetSource source, string input,
        string? nodeMember, bool includeStartup, CancellationToken token)
    {
        var owner = park.RenderWareScene?.OwnerPath ?? source.FileSystemPath!;
        var paths = new List<string?> { owner };
        if (File.Exists(input))
        {
            paths.Add(input);
        }
        if (Thps3Ps2ParkCatalog.FindDisc(input) is { } wad)
        {
            paths.Add(wad);
            paths.Add(FileSystemAssetSource.FindRelativeFile(Path.GetDirectoryName(wad)!, "SKATE3.HED"));
        }
        if (Thps3Ps2ParkPaths.DataForAsset(owner) is not { } data)
        {
            return paths;
        }

        paths.Add(Thps3Ps2ParkPaths.DefaultSource(data));
        if (source.FileSystemPath is { } bsp)
        {
            paths.Add(source.TryResolveCompanionPath(Path.GetFileNameWithoutExtension(bsp), [".tex"], ["TEX", "Textures"]));
            if (nodeMember is not null && Thps3Ps2ParkPaths.DirectoryChild(data, "pre") is { } pre)
            {
                paths.Add(Thps3Ps2ParkRestart.FindExpandedNodeScript(pre, nodeMember, token)?.FileSystemPath);
            }
            if (includeStartup && Thps3Ps2LevelManifest.TryResolve(bsp, out var loose) && loose is not null)
            {
                paths.Add(Thps3Ps2ParkPropSources.Find(source, loose.ManifestEntry, token)?.FileSystemPath);
                paths.Add(Thps3Ps2LevelPackages.FindExpandedLightingOwner(data));
            }
        }
        else if (Path.GetDirectoryName(owner) is { } packageDirectory)
        {
            // A physical PRE load consults sibling PRE tables to resolve unique scene and node owners.
            foreach (var file in new DirectoryInfo(packageDirectory).EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                if (file.Extension.Equals(".pre", StringComparison.OrdinalIgnoreCase) &&
                    (file.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    paths.Add(file.FullName);
                }
            }
        }
        return paths;
    }
}
