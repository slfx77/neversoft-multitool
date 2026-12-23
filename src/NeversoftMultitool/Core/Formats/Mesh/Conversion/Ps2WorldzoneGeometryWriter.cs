using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Scene;
using NeversoftMultitool.Core.Formats.Texture.Ps2Scene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     THAW PS2 worldzone leaves: per-sector placement, leaf filtering, and
///     billboard/overlay vertex transforms.
/// </summary>
internal static class Ps2WorldzoneGeometryWriter
{
    public static void PopulatePs2Worldzone(
        ModelDocument document,
        byte[] pakBytes,
        string sourceName,
        MeshChecksumTextureResolver? textureProvider,
        Ps2TexaTextureResolver? texaTextureProvider,
        Ps2Tex0ChecksumResolver? tex0Resolver,
        ZoneTextureCatalog? textureCatalog,
        string? textureSourceHint,
        WorldzoneTimeOfDay timeOfDay,
        float coordinateScale,
        Ps2WorldzoneLighting? lighting = null,
        Ps2GeomDebugCollector? debugCollector = null,
        IReadOnlyDictionary<string, bool>? visibilityOverrides = null,
        Ps2WorldzoneNativePreparation? nativePreparation = null,
        CancellationToken cancellationToken = default)
    {
        if (!float.IsFinite(coordinateScale) || coordinateScale <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(coordinateScale), coordinateScale,
                "Worldzone coordinate scale must be a finite positive value.");
        }

        // THAW worldzone MDLs normally do not expose a trusted normal stream.
        // Leave vertex colours as parsed unless a caller explicitly opts into
        // the synthetic worldzone lighting model. Guard the entire conversion,
        // including archive discovery and early returns, because this is
        // ThreadStatic state.
        ModelDocumentGeometryAdapter.ActivePs2WorldzoneLighting = lighting;
        try
        {
            var typedEntries = PakArchive.GetTypedEntries(pakBytes);
            nativePreparation?.SetGroupSources(typedEntries, pakBytes.LongLength);
            var isNetworkArchive =
                Path.GetFileName(sourceName).Contains("_net.", StringComparison.OrdinalIgnoreCase);
            var qbObjectResources = Ps2WorldzoneQbObjectResolver.Resolve(
                pakBytes,
                typedEntries,
                isNetworkArchive);
            var token = nativePreparation?.CancellationToken ?? cancellationToken;
            var levelTint = document.NativeSource is Ps2WorldzoneNativeSource native
                ? Ps2WorldzoneLevelTint.TryRead(native.Source, pakBytes, timeOfDay, token)
                : null;
            if (nativePreparation != null)
            {
                nativePreparation.Fog = levelTint?.Fog;
            }
            IReadOnlyDictionary<uint, Ps2WorldzoneNodeGates> nodeGates;
            Func<Ps2GeomLeaf, uint?>? sectorColour = null;
            if (levelTint is null)
            {
                nodeGates = Ps2WorldzoneQbObjectResolver.ResolveLevelGeometryGates(pakBytes, typedEntries, token);
            }
            else
            {
                nodeGates = Ps2WorldzoneQbObjectResolver.ResolveLevelGeometryGates(pakBytes, typedEntries, out var lightGroups, token);
                sectorColour = leaf => Ps2WorldzoneSectorTint.Resolve(leaf, levelTint, lightGroups);
            }
            var nodes = Ps2WorldzonePlacedModels.Read(pakBytes, typedEntries, token);
            var placedModels = nodes.Models;
            var ownModels = placedModels.Where(static model => model.Geometry is not null)
                .ToDictionary(static model => model.Geometry!.Offset);
            var sharedModels = document.NativeSource is Ps2WorldzoneNativeSource zone
                ? Ps2WorldzoneSharedModels.Read(zone.Source, [.. placedModels.Where(static model => model.Geometry is null)],
                    nativePreparation is not null, token)
                : [];
            // The engine's load-state rule (cfuncs.cpp:6276-6281): a sector
            // without CreatedAtStart is inactive until a script activates it.
            // TOD groups follow the Day/Night selection. Story sectors follow the original
            // startup state when available, with explicit visibility choices taking precedence.
            // Both routes offer the story states that only people wait on. People are skinned models of their own, which
            // only the document draws.
            var people = document.NativeSource is Ps2WorldzoneNativeSource
                ? Ps2WorldzonePeds.Read(pakBytes, typedEntries, token)
                : [];
            var visibility = new Ps2WorldzoneVisibility(document,
                [.. nodeGates.Where(gate => !nodes.Copies.ContainsKey(gate.Key)).Select(static gate => gate.Value)],
                [.. ownModels.Values, .. sharedModels.Select(static shared => shared.Model)], visibilityOverrides, isNetworkArchive, token,
                people.Select(static person => person.Gates));

            // The app's own view prepares its sky apart.
            if (nativePreparation is null && document.NativeSource is Ps2WorldzoneNativeSource game)
            {
                WorldzoneSky.TryRead(game.Source, pakBytes, typedEntries, timeOfDay, token)?.AppendTo(document, coordinateScale, token);
            }

            // Authored levellight nodes ship as document metadata → GLB scene
            // extras (positions rescaled into export space). Data-only: the
            // TOD scripts own live brightness, so application policy belongs
            // to consumers.
            var levelLights = Ps2WorldzoneQbObjectResolver.ResolveLevelLights(pakBytes, typedEntries);
            if (levelLights.Count > 0)
            {
                document.NativeMetadata.Add(new Ps2WorldzoneLevelLightsMetadata(
                    levelLights
                        .Select(light => light with { Position = light.Position * coordinateScale })
                        .ToList()));
            }

            Ps2WorldzoneNodeGates? GateFor(Ps2GeomLeaf leaf)
            {
                var owner = leaf.ActivationChecksum;
                return owner != 0 && nodeGates.TryGetValue(owner, out var gate) ? gate : null;
            }

            string? ExcludeReason(Ps2GeomLeaf leaf)
            {
                var gate = GateFor(leaf);
                if (gate is not null && visibility.ExcludePartReason(gate) is { } reason)
                {
                    return reason;
                }

                return ShouldIncludeWorldzoneLeaf(leaf, timeOfDay, gate)
                    ? null
                    : "time_of_day_night_overlay";
            }

            // The preparation for the app's own view keeps every texel as it is and needs no such rule.
            string? WhyNotSeen(Ps2GeomLeaf leaf, ZoneTextureCatalog? textures, Ps2Tex0ChecksumResolver? resolver) =>
                nativePreparation is null && textures is not null && Ps2GeomRenderSemantics.LeavesOutTransparentTexels(leaf) &&
                textures.IsTransparent(Ps2WorldzoneMaterialWriter.ResolvePs2GeomTextureChecksum(leaf, resolver))
                    ? "transparent_picture"
                    : null;

            var mdlEntries = typedEntries
                .Where(static entry => entry.TypeHash is
                    Ps2WorldzoneDetection.WorldzoneMdlTypeHash or
                    Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash)
                .ToList();
            var isLevel = mdlEntries.Exists(static entry => entry.TypeHash == Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash);

            if (mdlEntries.Count == 0)
            {
                ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
                return;
            }

            document.NativeMetadata.Add(new Ps2WorldzoneRenderMetadata(
                sourceName,
                mdlEntries.Count,
                timeOfDay.ToString(),
                coordinateScale));

            var materialCache = new Dictionary<Ps2WorldzoneMaterialWriter.Ps2WorldzoneMaterialKey, int>();
            // The placed props follow the scenes of the level.
            var qbWork = new List<PlacedScene>();
            foreach (var (typeHash, mdlEntry) in mdlEntries)
            {
                nativePreparation?.CancellationToken.ThrowIfCancellationRequested();
                var entryName = $"{mdlEntry.Offset:X8}";
                if (mdlEntry.Offset < 0 ||
                    mdlEntry.Size <= 0 ||
                    mdlEntry.Offset + mdlEntry.Size > pakBytes.Length)
                {
                    debugCollector?.AddRejection(new Ps2GeomLeafRejection(
                        entryName, "writer", "entry_out_of_bounds", -1, 0, 0,
                        Vector3.Zero, Vector3.Zero));
                    continue;
                }

                var mdlData = new byte[mdlEntry.Size];
                Array.Copy(pakBytes, mdlEntry.Offset, mdlData, 0, (int)mdlEntry.Size);
                var mdlName = entryName;
                mdlData = Ps2WorldzoneMdlPreamble.ExtendLevelMdlPreambleIfNeeded(pakBytes, mdlEntry, mdlData);
                if (!Ps2GeomFile.IsPakMdl(mdlData))
                {
                    debugCollector?.AddRejection(new Ps2GeomLeafRejection(
                        mdlName, "writer", "not_pak_mdl", -1, 0, 0,
                        Vector3.Zero, Vector3.Zero));
                    continue;
                }

                var mdlTextureHint = textureCatalog?.FindTextureEntryHintBefore(textureSourceHint, mdlEntry.Offset)
                                     ?? textureSourceHint;
                var mdlTex0Resolver = textureCatalog?.CreateTex0ChecksumResolver(mdlTextureHint)
                                      ?? tex0Resolver;
                var mdlDebugTex0Resolver = debugCollector != null || nativePreparation != null
                    ? textureCatalog?.CreateDebugTex0Resolver(mdlTextureHint)
                    : null;
                var geomScene = Ps2GeomFile.ParsePakMdl(
                    mdlData,
                    mdlName,
                    debugCollector != null ? debugCollector.AddRejection : null);
                if (typeHash == Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash)
                {
                    geomScene = Ps2WorldzonePlacedModels.PlaceObjects(geomScene, nodes);
                    geomScene = nativePreparation is null ? StillReflection.Apply(geomScene) : geomScene;
                }

                // Compact THAW object resources have no MDL bone-placement table.
                // Their preceding model QB establishes ownership and the main NQB
                // supplies every authored instance. A successfully resolved empty
                // set is intentional (for example script-created objects), so it
                // suppresses the legacy origin fallback too.
                if (geomScene.MdlPreamble is { Bones.Count: 0 } &&
                    qbObjectResources.TryGetValue(mdlEntry.Offset, out var qbResource))
                {
                    if (qbResource.Instances.Count > 0)
                    {
                        var qbPlacements = qbResource.Instances
                            .Select(static instance => (instance.Position, instance.Rotation))
                            .ToList();
                        qbWork.Add(new PlacedScene(mdlName, mdlEntry.Offset, geomScene, mdlTex0Resolver, mdlDebugTex0Resolver,
                            qbPlacements));
                    }
                    else
                    {
                        debugCollector?.AddRejection(new Ps2GeomLeafRejection(
                            mdlName, "writer", "qb_resolved_empty", -1,
                            geomScene.Leaves.Count, 0, Vector3.Zero, Vector3.Zero));
                    }

                    continue;
                }

                // The nodes of cars, boats and the like name the model itself.
                if (geomScene.MdlPreamble is { Bones.Count: 0 } && ownModels.TryGetValue(mdlEntry.Offset, out var placed))
                {
                    var places = visibility.Places(placed);
                    var whole = placed.Parts is { } parts ? Ps2WorldzonePlacedModels.Assemble(geomScene, parts) : geomScene;
                    if (places.Count > 0 && whole is not null)
                    {
                        qbWork.Add(new PlacedScene(mdlName, mdlEntry.Offset, whole, mdlTex0Resolver, mdlDebugTex0Resolver, places));
                    }
                    else
                    {
                        debugCollector?.AddRejection(new Ps2GeomLeafRejection(
                            mdlName, "writer", whole is null ? "part_without_placement" : "model_not_created", -1,
                            geomScene.Leaves.Count, 0, Vector3.Zero, Vector3.Zero));
                    }

                    continue;
                }

                // An object has its own origin. Without a node that names it, only a script knows where it goes.
                if (isLevel && typeHash == Ps2WorldzoneDetection.WorldzoneMdlTypeHash &&
                    geomScene.MdlPreamble is { Bones.Count: 0 })
                {
                    debugCollector?.AddRejection(new Ps2GeomLeafRejection(
                        mdlName, "writer", "object_without_placement", -1,
                        geomScene.Leaves.Count, 0, Vector3.Zero, Vector3.Zero));
                    continue;
                }

                var placements = geomScene.MdlPreamble?.Bones.Count > 0
                    ? Ps2MdlPlacementResolver.ResolveWorldzonePlacements(geomScene.MdlPreamble)
                    : [];

                var rootPlacements = new List<(Vector3 Position, Quaternion Rotation)>(1);
                var bonePlacements = new List<(Vector3 Position, Quaternion Rotation)>();
                if (placements.Count > 0)
                {
                    rootPlacements.Add((placements[0].Position, placements[0].Rotation));
                    bonePlacements.AddRange(placements.Skip(1).Select(static p => (p.Position, p.Rotation)));
                }
                else
                {
                    rootPlacements.Add((Vector3.Zero, Quaternion.Identity));
                }

                PopulatePs2WorldzoneLeaves(
                    document,
                    geomScene,
                    mdlName,
                    rootPlacements,
                    leaf => leaf.IsLocalSpace ? "wrong_space" : ExcludeReason(leaf) ?? WhyNotSeen(leaf, textureCatalog, mdlTex0Resolver),
                    materialCache,
                    textureProvider,
                    texaTextureProvider,
                    mdlTex0Resolver,
                    coordinateScale,
                    "world",
                    debugCollector,
                    mdlDebugTex0Resolver,
                    GateFor, nativePreparation, mdlEntry.Offset, sectorColour);

                if (bonePlacements.Count > 0)
                {
                    PopulatePs2WorldzoneLeaves(
                        document,
                        geomScene,
                        mdlName,
                        bonePlacements,
                        leaf => leaf.IsLocalSpace ? ExcludeReason(leaf) ?? WhyNotSeen(leaf, textureCatalog, mdlTex0Resolver) : "wrong_space",
                        materialCache,
                        textureProvider,
                        texaTextureProvider,
                        mdlTex0Resolver,
                        coordinateScale,
                        "local",
                        debugCollector,
                        mdlDebugTex0Resolver,
                        GateFor, nativePreparation, mdlEntry.Offset, sectorColour);
                }
                else if (debugCollector != null)
                {
                    // Local-space leaves need a bone placement to stand anywhere.
                    // Without one they cannot be emitted — but they must never
                    // vanish silently (the z_ch_net "missing computers" report).
                    for (var leafIndex = 0; leafIndex < geomScene.Leaves.Count; leafIndex++)
                    {
                        var leaf = geomScene.Leaves[leafIndex];
                        if (!leaf.IsLocalSpace)
                        {
                            continue;
                        }

                        var (dropMin, dropMax) = Ps2WorldzoneCompatibility.ComputeBbox(leaf.Vertices);
                        debugCollector.AddRejection(new Ps2GeomLeafRejection(
                            mdlName, "writer", "local_space_no_bone_placements", leafIndex,
                            leaf.Vertices.Length, leaf.DmaTex0, dropMin, dropMax));
                    }
                }
            }

            foreach (var shared in sharedModels)
            {
                var places = visibility.Places(shared.Model);
                if (places.Count > 0)
                {
                    var catalog = shared.PackageTextures.Value;
                    qbWork.Add(new PlacedScene(Path.GetFileName(shared.Model.Model.Replace('\\', '/')), null, shared.Scene,
                        catalog?.CreateTex0ChecksumResolver(shared.TextureHint), catalog?.CreateDebugTex0Resolver(shared.TextureHint),
                        places, catalog));
                }
            }

            foreach (var work in qbWork)
            {
                PopulatePs2WorldzoneLeaves(
                    document,
                    work.Scene,
                    work.MdlName,
                    work.Placements,
                    leaf => ExcludeReason(leaf) ?? WhyNotSeen(leaf, work.OwnTextures ?? textureCatalog, work.Tex0Resolver),
                    materialCache,
                    work.OwnTextures?.CreateTextureResolver() ?? textureProvider,
                    work.OwnTextures?.CreateTexaAwareTextureResolver() ?? texaTextureProvider,
                    work.Tex0Resolver,
                    coordinateScale,
                    "qb",
                    debugCollector,
                    work.DebugTex0Resolver,
                    GateFor, nativePreparation, work.MdlOffset, ownTextures: work.OwnTextures);
            }

            if (people.Count > 0 && nativePreparation is null && document.NativeSource is Ps2WorldzoneNativeSource home)
            {
                Ps2WorldzonePeople.Append(document, home.Source, pakBytes, typedEntries, people, visibility, visibilityOverrides,
                    coordinateScale, token);
            }

            ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        }
        finally
        {
            ModelDocumentGeometryAdapter.ActivePs2WorldzoneLighting = null;
        }
    }

    /// <summary>Dispatches the explicit native preparation before any compatibility leaf conversion.</summary>
    internal static void PopulatePs2WorldzoneLeaves(
        ModelDocument document, Ps2GeomScene scene, string mdlName,
        List<(Vector3 Position, Quaternion Rotation)> placements,
        Func<Ps2GeomLeaf, string?> leafExclusion,
        Dictionary<Ps2WorldzoneMaterialWriter.Ps2WorldzoneMaterialKey, int> materialCache,
        MeshChecksumTextureResolver? textureProvider, Ps2TexaTextureResolver? texaTextureProvider,
        Ps2Tex0ChecksumResolver? tex0Resolver, float coordinateScale, string space,
        Ps2GeomDebugCollector? debugCollector = null,
        Func<ulong, uint, Ps2GeomTextureResolution>? debugTex0Resolver = null,
        Func<Ps2GeomLeaf, Ps2WorldzoneNodeGates?>? gateResolver = null,
        Ps2WorldzoneNativePreparation? nativePreparation = null, long? physicalMdlOffset = null,
        Func<Ps2GeomLeaf, uint?>? sectorColour = null, ZoneTextureCatalog? ownTextures = null)
    {
        if (nativePreparation is not null)
        {
            nativePreparation.Append(scene, mdlName, placements, leafExclusion, debugTex0Resolver, space,
                physicalMdlOffset, sectorColour, ownTextures);
            return;
        }
        Ps2WorldzoneCompatibility.PopulatePs2WorldzoneLeaves(document, scene, mdlName, placements,
            leafExclusion, materialCache, textureProvider, texaTextureProvider, tex0Resolver,
            coordinateScale, space, debugCollector, debugTex0Resolver, gateResolver, sectorColour);
    }

    internal static (Vector3 Min, Vector3 Max) ComputeBbox(Ps2Vertex[] vertices)
        => Ps2WorldzoneCompatibility.ComputeBbox(vertices);

    private static bool ShouldIncludeWorldzoneLeaf(
        Ps2GeomLeaf leaf,
        WorldzoneTimeOfDay timeOfDay,
        Ps2WorldzoneNodeGates? gates)
    {
        if (timeOfDay is WorldzoneTimeOfDay.All)
        {
            return true;
        }

        var layer = Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(leaf, gates);
        return timeOfDay is WorldzoneTimeOfDay.Night
            ? layer != Ps2GeomRenderLayer.DayOverlay
            : layer != Ps2GeomRenderLayer.NightOverlay;
    }

    /// <summary>A model that nodes place, after the level itself.</summary>
    private sealed record PlacedScene(
        string MdlName, long? MdlOffset, Ps2GeomScene Scene,
        Ps2Tex0ChecksumResolver? Tex0Resolver, Func<ulong, uint, Ps2GeomTextureResolution>? DebugTex0Resolver,
        List<(Vector3 Position, Quaternion Rotation)> Placements, ZoneTextureCatalog? OwnTextures = null);
}
