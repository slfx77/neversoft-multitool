using System.CommandLine;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Mesh.Detection;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Video;
using NeversoftMultitool.Core.Rendering;

namespace NeversoftMultitool.CLI;

/// <summary>Captures original models, selected THPS3 animation poses and placed DDM levels through the GUI's native renderer.</summary>
public static class MeshRenderCommand
{
    internal const string UnsupportedPlatformMessage =
        "Native mesh rendering requires the Windows build and Direct3D 12. " +
        "The portable build does not support this native capture operation.";
    internal const string CollisionOverlayRequiresPs3Park =
        "--collision-overlay requires a native Project 8 PS3 level with a resolved collision surface.";
    internal const string CollisionOverlayRequiresSupportedLevel =
        "--collision-overlay requires an ordered PlayStation level or a native Project 8 PS3 level with a resolved collision surface.";

    public static Command Create()
    {
#if WINDOWS_GUI
        return Create(MeshNativeRenderService.RenderAsync, Console.Out);
#else
        return Create(null, Console.Out);
#endif
    }

    /// <summary>Uses the production parser and validation with a borrowed output and capture operation.</summary>
    internal static Command Create(Func<MeshRenderOptions, Action<string>, CancellationToken, Task>? render,
        TextWriter output)
    {
        var catalog = CliHelp.Catalog;
        var input = new Argument<string>("input")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.input.Help")
        };
        var entry = new Option<string?>("--entry")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.entry.Help")
        };
        var level = new Option<string?>("--level")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.level.Help")
        };
        var noLevelObjects = new Option<bool>("--no-level-objects")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.noLevelObjects.Help")
        };
        var collisionOverlay = MeshExportCliOptions.CreateCollisionOverlayOption();
        collisionOverlay.Description = CliHelp.Get("UI.OverlayAProvenInlineOrExactOwnerCollisionSurface");
        var destination = new Option<string?>("-o", "--output")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.destination.Help")
        };
        var size = new Option<int>("-s", "--size")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.size.Help"),
            DefaultValueFactory = _ => 512
        };
        var azimuth = new Option<float?>("--azimuth")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.azimuth.Help")
        };
        var elevation = new Option<float?>("--elevation")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.elevation.Help")
        };
        var eye = new Option<string?>(ViewPose.EyeOptionName)
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.eye.Help")
        };
        var target = new Option<string?>("--camera-target")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.target.Help")
        };
        var up = new Option<string?>("--camera-up")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.up.Help")
        };
        var aspect = new Option<float?>("--camera-aspect")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.aspect.Help")
        };
        var fov = new Option<float?>(ViewPose.FovOptionName)
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.fov.Help")
        };
        var cameraSize = new Option<string?>(ViewPose.SizeOptionName)
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.cameraSize.Help")
        };
        var preset = new Option<string?>("--preset")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.preset.Help")
        };
        var texture = new Option<string?>("--tex")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.texture.Help")
        };
        var ddx = new Option<string?>("--ddx")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.ddx.Help")
        };
        var textures = new Option<string?>("-t", "--textures")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.textures.Help")
        };
        var animation = new Option<string?>("--animation")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.animation.Help")
        };
        var skater = new Option<string?>("--skater")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.skater.Help")
        };
        var time = new Option<float?>("--time")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.time.Help")
        };
        var worldzoneTime = new Option<string?>("--worldzone-time-of-day")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.worldzoneTime.Help")
        };
        var worldzoneState = new Option<string[]>("--worldzone-state")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.worldzoneState.Help"),
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false
        };
        var worldzonePixel = new Option<string?>("--worldzone-pixel")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.worldzonePixel.Help")
        };
        var skyBackground = new Option<bool>("--sky-background")
        {
            Description = CliHelp.Get("CLI.Help.MeshRenderCommand.Create.skyBackground.Help")
        };
        var command = new Command("mesh-render",
            CliHelp.Get("CLI.Help.MeshRenderCommand.Create.command.Help"));
        command.Arguments.Add(input);
        command.Options.Add(entry);
        command.Options.Add(level);
        command.Options.Add(noLevelObjects);
        command.Options.Add(collisionOverlay);
        command.Options.Add(destination);
        command.Options.Add(size);
        command.Options.Add(azimuth);
        command.Options.Add(elevation);
        command.Options.Add(eye);
        command.Options.Add(target);
        command.Options.Add(up);
        command.Options.Add(aspect);
        command.Options.Add(fov);
        command.Options.Add(cameraSize);
        var (yaw, pitch) = MeshRenderPerspective.AddAngleOptions(command);
        command.Options.Add(preset);
        command.Options.Add(texture);
        command.Options.Add(ddx);
        command.Options.Add(textures);
        command.Options.Add(animation);
        command.Options.Add(skater);
        command.Options.Add(time);
        command.Options.Add(worldzoneTime);
        command.Options.Add(worldzoneState);
        command.Options.Add(worldzonePixel);
        command.Options.Add(skyBackground);
        command.SetAction(async (parsed, token) =>
        {
            using var localization = CliHelp.Use(catalog);
            return await ExecuteAsync(new MeshRenderOptions(
                parsed.GetValue(input)!, parsed.GetValue(destination), parsed.GetValue(size),
                parsed.GetValue(azimuth), parsed.GetValue(elevation) ?? 10, parsed.GetValue(preset),
                parsed.GetValue(texture), parsed.GetValue(ddx), parsed.GetValue(textures))
            {
                EntryPath = parsed.GetValue(entry),
                LevelName = parsed.GetValue(level),
                IncludeLevelObjects = !parsed.GetValue(noLevelObjects),
                IncludeCollisionOverlay = parsed.GetValue(collisionOverlay),
                SkaterId = parsed.GetValue(skater),
                AnimationPath = parsed.GetValue(animation),
                WorldzoneTime = parsed.GetValue(worldzoneTime),
                WorldzoneStates = parsed.GetValue(worldzoneState) ?? [],
                WorldzonePixel = parsed.GetValue(worldzonePixel),
                SkyBackground = parsed.GetValue(skyBackground),
                CameraEye = parsed.GetValue(eye),
                CameraTarget = parsed.GetValue(target),
                CameraUp = parsed.GetValue(up),
                CameraAspect = parsed.GetValue(aspect),
                CameraFov = parsed.GetValue(fov),
                CameraSize = parsed.GetValue(cameraSize),
                CameraAngles = (parsed.GetValue(yaw), parsed.GetValue(pitch)),
                ExplicitElevation = parsed.GetValue(elevation).HasValue,
                AnimationTimeSeconds = parsed.GetValue(time)
            }, render, output, token)
                .ConfigureAwait(false);
        });
        return command;
    }

    internal static async Task<int> ExecuteAsync(MeshRenderOptions options,
        Func<MeshRenderOptions, Action<string>, CancellationToken, Task>? render, TextWriter output,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var published = 0;
        try
        {
            options = ThawWorldzoneNamedInput.Resolve(options, cancellationToken);
            var isWorldzone = options.IsWorldzone;
            if (options.WorldzonePixel is not null && !isWorldzone)
            {
                await output.WriteLineAsync(CliHelp.Get("CLI.Console.MeshRender.WorldzonePixelOnly")).ConfigureAwait(false);
                return 1;
            }
            if (options.WorldzoneStates.Length > 0 && !isWorldzone)
            {
                await output.WriteLineAsync(CliHelp.Get("CLI.Console.MeshRender.WorldzoneStateOnly")).ConfigureAwait(false);
                return 1;
            }
            if (options.SkyBackground && !isWorldzone)
            {
                await output.WriteLineAsync(CliHelp.Get("CLI.Console.MeshRender.WorldzoneSkyOnly")).ConfigureAwait(false);
                return 1;
            }
            var foundry = isWorldzone ? null : FoundryCaptureCommand.Select(options, cancellationToken);
            if (render is null && !isWorldzone && foundry is null)
            {
                await output.WriteLineAsync(CliHelp.Format(CliHelp.Catalog,
                    "CLI.Console.MeshRender.NativeMeshRenderingRequiresTheWindows")).ConfigureAwait(false);
                return 2;
            }

            if (foundry is not null)
            {
                FoundryCaptureCommand.Render(foundry, options, Published, cancellationToken);
            }
            else if (isWorldzone)
            {
                Validate(options, cancellationToken);
                await ThawWorldzoneCaptureCommand.RenderAsync(options, Published, output, cancellationToken).ConfigureAwait(false);
                if (options.WorldzonePixel is not null)
                {
                    return 0;
                }
            }
            else
            {
                Validate(options, cancellationToken);
                if (options.WorldzoneTime != null)
                {
                    throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.WorldzoneTimeOnly"));
                }
                if (options.HasCamera)
                {
                    options = options with { NativeCamera = MeshRenderPerspective.Parse(options) };
                }
                await render!(options, Published, cancellationToken).ConfigureAwait(false);
            }
            await output.WriteLineAsync(CliHelp.Format(CliHelp.Catalog,
                "CLI.Console.MeshRender.DonePNGImageSRendered",
                published)).ConfigureAwait(false);
            return 0;
        }
        catch (Exception failure)
        {
            // Do not normalize errors that still own native, writer or original-source prerequisites.
            if (MeshExportCliOptions.HasPendingRetirement(failure))
            {
                throw;
            }
            if (DdxCompanionTextureCache.GetRetirement(failure) is { } retirement)
            {
                try
                {
                    await retirement.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception cleanup)
                {
                    failure.Data[MeshExportCliOptions.PendingRetirementDataKey] = retirement;
                    failure.Data["MeshRenderCommand.RetirementCleanupFailure"] = cleanup;
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
                }
            }
            if (failure is OperationCanceledException)
            {
                throw;
            }
            var message = options.WorldzonePixel is not null
                ? CliHelp.Format("CLI.Console.MeshRender.WorldzonePixelFailed", failure.Message)
                : CliHelp.Format("CLI.Console.MeshRender.NativeMeshRenderFailedAfterCompleted", published, failure.Message);
            await output.WriteLineAsync(message).ConfigureAwait(false);
            return 1;
        }

        void Published(string path)
        {
            published++;
            output.WriteLine(CliHelp.Format(CliHelp.Catalog, "CLI.Console.MeshRender.Rendered", path));
        }
    }

    internal static void Validate(MeshRenderOptions options, CancellationToken cancellationToken = default)
    {
        if (options.IncludeCollisionOverlay && (options.IsWorldzone || options.SkaterId is not null ||
            options.AnimationPath is not null || options.TexturePath is not null || options.DdxPath is not null ||
            options.DdmTexturePath is not null))
        {
            throw new ArgumentException(CollisionOverlayRequiresSupportedLevel, nameof(options));
        }

        var cartridge = IsLevelCartridge(options.Input);
        var isNds = cartridge && Path.GetExtension(options.Input).Equals(".nds", StringComparison.OrdinalIgnoreCase);
        var selectsPark = options.LevelName is not null && !cartridge;
        var existingPark = selectsPark && NamedParkRenderInput.IsCandidate(options.Input, cancellationToken);
        var pspPark = selectsPark && !existingPark && NamedParkRenderInput.IsPspCandidate(options.Input);
        using var handset = selectsPark && !existingPark && !pspPark
            ? DhjLevelCatalog.TryOpen(options.Input, cancellationToken) : null;
        var ndsFolder = selectsPark && !existingPark && !pspPark && handset is null &&
            NamedParkRenderInput.IsNdsFolderCandidate(options.Input, cancellationToken);
        var isNamedPark = existingPark || pspPark || handset is not null || ndsFolder;
        if (options.LevelName is null && options.EntryPath is null && options.SkaterId is null)
        {
            if (NamedParkRenderInput.IsScenePackage(options.Input, cancellationToken) || NamedParkRenderInput.IsThps4Scene(options.Input))
            {
                if (options.TexturePath != null || options.DdxPath != null || options.DdmTexturePath != null ||
                    options.AnimationPath != null || options.AnimationTimeSeconds != null)
                {
                    throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.ParkOwnsInputs"), nameof(options));
                }
            }
            else if (Thps4PcParkCatalog.FindManifest(options.Input) != null ||
                     (Directory.Exists(options.Input) || Path.GetFileName(options.Input).Equals("qb_scripts.prx", StringComparison.OrdinalIgnoreCase))
                     && NamedParkRenderInput.IsCandidate(options.Input, cancellationToken))
            {
                throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.SelectPark"), nameof(options));
            }
        }
        if (!options.IncludeLevelObjects && (options.LevelName is null || !isNds && !ndsFolder && !pspPark))
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.LevelObjectsNeedLevel"), nameof(options));
        }
        if (options.LevelName is { } level && (string.IsNullOrWhiteSpace(level) ||
            (!cartridge && !isNamedPark) ||
            options.EntryPath is not null || options.SkaterId is not null || options.TexturePath is not null ||
            options.DdxPath is not null || options.DdmTexturePath is not null || options.AnimationPath is not null))
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.LevelNeedsCart"), nameof(options));
        var member = options.EntryPath is { } entryPath
            ? MeshRenderArchiveInput.NormalizeEntryPath(entryPath, CliHelp.Catalog) : options.Input;
        var hasInstallRoster = false;
        if (options.SkaterId is { } id)
        {
            if (!IsValidSkaterId(id))
                throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.InvalidSkaterId"), nameof(options));
            hasInstallRoster = SkaterMeshCommand.FindPlayStationRoster(options.Input) is not null ||
                NgageSkaterCatalog.FindArchivePath(options.Input) is not null ||
                Thps4Ps2ShopCatalog.FindSourcePath(options.Input) is not null ||
                Thps4PcSkaterCatalog.FindProfilePath(options.Input) is not null ||
                ThawXenSkaterCatalog.FindProfilePath(options.Input) is not null ||
                P8SkaterCatalog.FindProfilePath(options.Input) is not null ||
                PspRemixSkaterPortraits.FindOwner(options.Input) is not null ||
                PspProject8SkaterPortraits.ReadInstall(options.Input, cancellationToken).Count > 0 ||
                Thug2XbxSkaterCatalog.Read(options.Input) is not null;
            if (hasInstallRoster && (options.EntryPath is not null || options.AnimationPath is not null))
                throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.PsxSkaterOwnsPose"), nameof(options));
            hasInstallRoster |= options.EntryPath is null && Thps3SkaterInstall.FindRosterPath(options.Input) is not null;
            if (!hasInstallRoster && IsNdsRosterInput(options.Input, cancellationToken))
            {
                if (options.EntryPath is not null || options.AnimationPath is not null)
                    throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.PsxSkaterOwnsPose"), nameof(options));
                hasInstallRoster = true;
            }
            if (!hasInstallRoster && GbaSkaterRoster.HasCandidate(options.Input, cancellationToken))
            {
                if (options.EntryPath is not null || options.AnimationPath is not null || options.AnimationTimeSeconds is not null)
                {
                    throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.GbaSkaterStaticPose"), nameof(options));
                }
                hasInstallRoster = true;
            }
            if (!hasInstallRoster && N64SkaterExportCommand.FindCartridge(options.Input, cancellationToken) is not null)
            {
                ValidateN64SkaterOptions(options);
                hasInstallRoster = true;
            }
            if (!hasInstallRoster && !Path.GetFileName(member).Equals("skater_profile.qb", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.SkaterNeedsRoster"), nameof(options));
            if (options.TexturePath is not null || options.DdxPath is not null || options.DdmTexturePath is not null)
                throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.SkaterOwnsTextures"), nameof(options));
        }
        MeshRenderPerspective.ValidateFraming(options);
        if (!string.IsNullOrWhiteSpace(options.Preset) && !options.ObjectReview)
        {
            throw new ArgumentException(CliHelp.Format(CliHelp.Catalog,
                "CLI.Console.MeshRender.UnknownPresetSupportedObjectReview"), nameof(options));
        }
        if (options.AnimationTimeSeconds is { } time &&
            (!float.IsFinite(time) || time < 0 || options.AnimationPath is null && options.SkaterId is null && !options.IsWorldzone))
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.InvalidAnimationTime"), nameof(options));
        }
        if (options.AnimationPath is { } animationPath && !File.Exists(animationPath))
        {
            throw new FileNotFoundException(CliHelp.Get("CLI.Console.MeshRender.AnimationMustExist"), animationPath);
        }
        if (!File.Exists(options.Input) && !((hasInstallRoster || isNamedPark) && Directory.Exists(options.Input)))
        {
            throw new FileNotFoundException(CliHelp.Format(CliHelp.Catalog,
                "CLI.Console.MeshRender.InputMustBeOneExistingOriginal"), options.Input);
        }
        foreach (var path in new[] { options.TexturePath, options.DdxPath, options.DdmTexturePath })
        {
            if (path is not null && !File.Exists(path) && !Directory.Exists(path))
            {
                throw new FileNotFoundException(CliHelp.Format(CliHelp.Catalog,
                    "CLI.Console.MeshRender.TextureCompanionPathDoesNotExist"), path);
            }
        }
    }

    internal static bool IsLevelCartridge(string path) =>
        !Directory.Exists(path) && (path.EndsWith(".nds", StringComparison.OrdinalIgnoreCase) ||
                                   path.EndsWith(".gba", StringComparison.OrdinalIgnoreCase));

    internal static bool IsNdsRosterInput(string path, CancellationToken token) =>
        Path.GetExtension(path).Equals(".nds", StringComparison.OrdinalIgnoreCase) ||
        (Directory.Exists(path) && NdsLevelExportCommand.FindCartridges(path, token).Length != 0);

    internal static void ValidateN64SkaterOptions(MeshRenderOptions options)
    {
        if (options.EntryPath is not null || options.AnimationPath is not null || options.AnimationTimeSeconds is not null)
        {
            throw new ArgumentException(CliHelp.Get("CLI.Console.MeshRender.N64SkaterStaticPose"), nameof(options));
        }
    }

    internal static bool IsValidSkaterId(string? id) =>
        id is not null && VideoOutputStemPlanner.IsSafeOutputStem(id) &&
        id.All(static c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}

/// <summary>One immutable capture request; optional original SKA and time select a strict native DFF animation pose.</summary>
internal sealed record MeshRenderOptions(string Input, string? Output, int Size, float? Azimuth,
    float Elevation, string? Preset, string? TexturePath, string? DdxPath, string? DdmTexturePath)
{
    internal bool IsWorldzone => LevelName is null && SkaterId is null &&
        MeshTypeDetector.IsWorldzoneCandidate(EntryPath ?? Input);

    /// <summary>Exact archive-relative path, or null to retain loose-file input.</summary>
    internal string? EntryPath { get; init; }
    internal string? LevelName { get; init; }
    internal bool IncludeLevelObjects { get; init; } = true;
    internal bool IncludeCollisionOverlay { get; init; }
    internal string? SkaterId { get; init; }
    internal string? AnimationPath { get; init; }
    internal float? AnimationTimeSeconds { get; init; }
    internal string? WorldzoneTime { get; init; }
    internal string[] WorldzoneStates { get; init; } = [];
    internal string? WorldzonePixel { get; init; }
    internal bool SkyBackground { get; init; }
    internal string? CameraEye { get; init; }
    internal string? CameraTarget { get; init; }
    internal string? CameraUp { get; init; }
    internal float? CameraAspect { get; init; }
    internal float? CameraFov { get; init; }
    internal string? CameraSize { get; init; }
    internal (float? Yaw, float? Pitch) CameraAngles { get; init; }
    internal MeshRenderPerspective? NativeCamera { get; init; }
    internal bool ExplicitElevation { get; init; }
    internal bool HasCamera => CameraEye != null || CameraTarget != null || CameraUp != null || CameraAspect.HasValue ||
        CameraFov.HasValue || CameraSize != null || HasCameraAngles;
    internal bool HasCameraAngles => CameraAngles.Yaw.HasValue || CameraAngles.Pitch.HasValue;
    internal bool ObjectReview => string.Equals(Preset, "object-review", StringComparison.OrdinalIgnoreCase);

    /// <summary>Scopes a GBA park's table-index filename to the selected cartridge.</summary>
    internal string GetOutputStem(string sourceName)
    {
        var stem = MeshTypeDetector.GetStem(sourceName);
        return LevelName is not null && Path.GetExtension(Input).Equals(".gba", StringComparison.OrdinalIgnoreCase)
            ? $"{Path.GetFileNameWithoutExtension(Input)}_{stem}"
            : stem;
    }

    /// <summary>Samples the original registered roster idle at the gallery pose, or an explicit SKA at its start.</summary>
    internal float ResolveDffPoseTime(double? duration)
    {
        var defaultTime = SkaterId is not null && AnimationPath is null ? (float)DffPs2SkinSceneAdapter.SkaterIdleThumbnailSeconds : 0;
        return ResolvePoseTime(duration, defaultTime);
    }

    internal float ResolveRosterPoseTime(double? duration) => ResolvePoseTime(duration, 0);

    private float ResolvePoseTime(double? duration, float defaultTime)
    {
        var time = AnimationTimeSeconds ?? defaultTime;
        if (duration is not { } end || !double.IsFinite(end) || !float.IsFinite(time) || time < 0 || time > end)
        {
            throw new ArgumentOutOfRangeException(nameof(AnimationTimeSeconds), CliHelp.Get("CLI.Console.MeshRender.TimeOutsideClip"));
        }
        return time;
    }
}
