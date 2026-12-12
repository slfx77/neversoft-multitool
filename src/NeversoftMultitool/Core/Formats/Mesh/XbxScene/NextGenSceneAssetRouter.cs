using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Core.Formats.Mesh.XbxScene;

/// <summary>
///     One-pass content router shared by CLI conversion and GUI scanning for the
///     big-endian Xbox 360 / PS3 scene family. It publishes native-skin provenance
///     only when the strict parser succeeds; malformed later skins may remain
///     viewable through the existing rigid recovery reader.
/// </summary>
internal static class NextGenSceneAssetRouter
{
    internal static NextGenSceneAssetRoute? TryParse(
        string fileName, byte[] data, AssetSource source, bool loadParkTextures = false,
        CancellationToken cancellationToken = default)
    {
        if (NextGenSceneFile.IsNextGenScene(data))
        {
            return Parse(fileName, data, source, loadParkTextures, cancellationToken);
        }
        var skin = P8XenDeflatedSkin.TryParse(fileName, data, cancellationToken);
        return skin is null ? null : new NextGenSceneAssetRoute(skin, "Xbox 360 (Project 8)", false, true, false);
    }

    /// <summary>
    ///     Production AssetSource route. PS3 VRAM is an authored sibling, so an
    ///     archive source must resolve it in the selected entry's exact directory
    ///     rather than through the general archive-wide basename fallback.
    /// </summary>
    internal static NextGenSceneAssetRoute Parse(
        string fileName,
        byte[] data,
        AssetSource source,
        bool loadParkTextures = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        cancellationToken.ThrowIfCancellationRequested();
        if (ThawXenParkSource.TryResolve(source, cancellationToken) is { } parkBank)
        {
            return new NextGenSceneAssetRoute(
                ThawXenRigidSceneFile.Parse(fileName, data), "Xbox 360 (THAW)", false, false, false)
            {
                ThawXenParkTextureBank = parkBank
            };
        }
        if (ProvingGroundXenParkSource.Resolve(source, cancellationToken) is { } region360)
        {
            var library = new FileSystemAssetSource(region360.MaterialLibrary).ReadBytes();
            var bell = region360.Zone == ProvingGroundXenParkSource.BellZone;
            var materials = ProvingGroundXenParkMaterials.Read(data, library, cancellationToken, bell);
            var scene = ProvingGroundXenParkSceneFile.Parse(data, materials, cancellationToken,
                bedroom: region360.Zone == ProvingGroundXenParkSource.BedroomZone, bell: bell);
            return new NextGenSceneAssetRoute(scene, "Xbox 360 (Proving Ground level)", false, false, false)
            {
                ProvingGroundXenParkName = region360.Name,
                IsProvingGroundXenBell = bell,
                ProvingGroundXenBaseTextures = loadParkTextures ? region360.LoadTextures(scene, cancellationToken) : null
            };
        }
        if (ProvingGroundXenPropSource.Resolve(source, cancellationToken) is { } xenProp)
        {
            var (scene, textures) = xenProp.Read(data, loadParkTextures, cancellationToken);
            return new NextGenSceneAssetRoute(scene, "Xbox 360 (Proving Ground prop)", false, false, false)
            {
                ProvingGroundXenPropName = xenProp.Name,
                ProvingGroundXenBaseTextures = textures
            };
        }
        using var park = P8Ps3ParkSource.TryOpen(source, cancellationToken);
        if (park is not null)
        {
            var scene = Project8Ps3ParkSceneFile.Parse(data, park.GeometryVram.ReadBytes(), cancellationToken);
            return new NextGenSceneAssetRoute(scene, "PS3 (Project 8 park)", false, false, false)
            {
                P8Ps3ParkName = park.ParkName,
                TrainingScene = loadParkTextures ? P8Ps3TrainingScene.Read(park.OriginalMain, scene, cancellationToken) : null,
                P8Ps3ParkTextures = loadParkTextures ? park.LoadTextureBank(scene, cancellationToken) : null
            };
        }
        using var region = ProvingGroundPs3ParkSource.TryOpen(source, cancellationToken);
        if (region is not null)
        {
            var scene = region.Parse(data, cancellationToken);
            return new NextGenSceneAssetRoute(scene, "PS3 (Proving Ground level)", false, false, false)
            {
                ProvingGroundPs3ParkName = region.Name,
                ProvingGroundPs3BaseTextures = loadParkTextures ? ProvingGroundPs3GlobalTextures.WithGlobals(source,
                    scene, region.LoadTextures(scene, cancellationToken), true, cancellationToken) : null
            };
        }
        using var prop = ProvingGroundPs3PropSource.TryOpen(source, cancellationToken);
        if (prop is not null)
        {
            var scene = prop.Parse(data, cancellationToken);
            return new NextGenSceneAssetRoute(scene, "PS3 (Proving Ground prop)", false, false, false)
            {
                ProvingGroundPs3PropName = prop.Name,
                ProvingGroundPs3BaseTextures = loadParkTextures ? prop.LoadTextures(scene, cancellationToken) : null
            };
        }
        return Parse(
            GetEntryBasename(fileName),
            data,
            name => ProvingGroundPs3SkinSource.TryRead(source, data, name, cancellationToken) ??
                (source is ArchiveAssetSource archive ? archive.TryReadSameDirectoryCompanion(name) : source.TryReadCompanion(name)),
            cancellationToken);
    }

    internal static NextGenSceneAssetRoute Parse(
        string fileName,
        byte[] data,
        Func<string, byte[]?>? companionReader = null, CancellationToken cancellationToken = default)
    {
        if (!NextGenSceneFile.IsNextGenScene(data))
        {
            throw new InvalidDataException("Not a next-generation Neversoft scene");
        }

        var usesThawLayout = NextGenSceneFile.UsesThawSceneLayout(data);
        if (!usesThawLayout && Project8XenRigidSceneFile.TryParse(fileName, data, cancellationToken) is { } rigid)
        {
            return new NextGenSceneAssetRoute(rigid, "Xbox 360 (Project 8 rigid)", false, false, false)
            {
                IsP8XenRigid = true
            };
        }
        if (usesThawLayout && NextGenSceneFile.IsThawXenSkinFileName(fileName))
        {
            return new NextGenSceneAssetRoute(
                NextGenSceneFile.ParseThawXenSkin(fileName, data),
                "Xbox 360 (THAW)",
                true,
                false,
                false);
        }

        if (!usesThawLayout && NextGenSceneFile.IsThawXenSkinFileName(fileName))
        {
            try
            {
                return new NextGenSceneAssetRoute(
                    NextGenSceneFile.ParseLaterXenSkin(fileName, data),
                    "Xbox 360 (Project 8/Proving Ground)",
                    false,
                    true,
                    false);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException
                                           or OverflowException or IndexOutOfRangeException)
            {
                // Continue into the rigid reader. This is intentionally not a
                // native-skin verdict and therefore cannot authorize a later rig.
            }
        }

        var companionName = NextGenSceneFile.GetVramCompanionName(fileName);
        byte[]? vram = null;
        if (companionName != null)
        {
            vram = companionReader?.Invoke(companionName)
                   ?? throw new InvalidDataException(
                       $"PS3 scene VRAM companion '{companionName}' was not found");
        }

        if (!usesThawLayout &&
            NextGenSceneFile.IsLaterPs3SkinFileName(fileName) &&
            vram != null)
        {
            try
            {
                var skin = NextGenSceneFile.ParseLaterPs3Skin(fileName, data, vram);
                return new NextGenSceneAssetRoute(
                    skin, skin.NativeSkinProfile == XbxNativeSkinProfile.ProvingGroundPs3 ? "PS3 (Proving Ground)" : "PS3 (Project 8)",
                    false,
                    false,
                    true);
            }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentException
                                           or OverflowException or IndexOutOfRangeException)
            {
                // Preserve the recoverable rigid viewer for malformed P8 skins.
                // A PG scatter descriptor must also pass exact validation during recovery.
            }
        }

        var displayFormat = (fileName.EndsWith(".ps3", StringComparison.OrdinalIgnoreCase), usesThawLayout) switch
        {
            (true, _) => "PS3 (Project 8/Proving Ground)",
            (_, true) => "Xbox 360 (THAW)",
            _ => "Xbox 360 (Project 8/Proving Ground)"
        };
        return new NextGenSceneAssetRoute(
            NextGenSceneFile.Parse(data, vram),
            displayFormat,
            false,
            false,
            false);
    }

    private static string GetEntryBasename(string name)
    {
        var normalized = name.Replace('\\', '/');
        var separator = normalized.LastIndexOf('/');
        return separator < 0 ? normalized : normalized[(separator + 1)..];
    }
}
