using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads each authored world and its dictionary in its own source namespace.</summary>
internal static class RwBspModelParser
{
    internal static ModelDocument Parse(MeshImportRequest request)
    {
        var (entry, skyWorld, nodes, lighting, scripts, models) = ReadComposition(request.Source, request.IncludeLevelObjects,
            request.CancellationToken);
        var source = entry is not null && request.Source is ArchiveAssetSource archived
            ? new MeshCompanionResolver.SameDirectoryArchiveAssetSource(archived) : request.Source;
        var main = ReadWorld(source, request.FileName, request.TexturePath, request.CancellationToken) with { Sky = skyWorld };
        var (pieces, level, globals) = ReadPieces(nodes, scripts, request);
        if (pieces is not null && level is not null)
        {
            main = main with { AbsentSectors = Absent(main.World, pieces) };
            Thps3Ps2LevelGround.Settle(pieces, level, globals, main.World, main.AbsentSectors, request.CancellationToken);
        }

        main = main.PrepareStaticLoad(entry, request.CancellationToken);
        var startupProps = ReadStartupProps(request, main.World, entry, nodes);
        if (startupProps is not null)
        {
            main = main with { StartupProps = startupProps, StartupLighting = lighting };
        }

        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.RenderWareBsp, main);
        if (pieces is not null)
        {
            LevelParts.AddSwitches(pieces, main.World.Sections.Select(static sector => sector.RenderInfo?.SectorKey).OfType<uint>(), document);
        }

        if (main.Sky is { } sky)
        {
            AppendRwBspMaterials(document, sky.World);
            RwBspGeometryWriter.PopulateRwBsp(document, sky.World, sky.TextureProvider,
                namePrefix: "sky__", primitiveMetadata: new PsxSkyRenderMetadata(LayerIndex: 0),
                textureNamePrefix: "sky__", includeUntexturedMaterials: true, cancellationToken: request.CancellationToken);
        }

        var materialStart = document.Materials.Count;
        AppendRwBspMaterials(document, main.World);
        RwBspGeometryWriter.PopulateRwBsp(document, main.World, main.TextureProvider, materialStart,
            textureNamePrefix: main.Sky is null ? null : "level__", cancellationToken: request.CancellationToken,
            absentSections: main.AbsentSectors);

        if (entry is not null)
        {
            document.NativeMetadata.Add(new Thps3Ps2LevelCompositionMetadata(entry.DisplayName,
                entry.LoadScriptName, entry.LevelAssetPath, entry.SkyAssetPath, entry.BackgroundColor)
            {
                ClipDistances = entry.ClipDistances,
                NodeArrayAssetPath = entry.NodeArrayAssetPath,
                PlayerOneRestart = Thps3Ps2ParkRestart.Read(nodes, request.CancellationToken)
            });
            if (entry.BackgroundColor is { } backdrop)
            {
                document.NativeMetadata.Add(new PsxSkyBackdropMetadata(backdrop));
            }
            if (startupProps is not null)
            {
                foreach (var prop in startupProps)
                {
                    request.CancellationToken.ThrowIfCancellationRequested();
                    RwGeometryWriter.AppendParkProp(document, prop, main.TextureProvider);
                }
                ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
            }

            if (pieces is not null && level is not null && models is not null && OpenModels(models) is { } files)
            {
                using (files)
                {
                    LevelModels.Append(document, pieces, files.ReadRigid, request.CancellationToken);
                    Thps3Ps2LevelPeople.Append(document, pieces, files, level, globals, request.CancellationToken);
                }

                ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
            }
        }
        return document;
    }

    // A level whose models cannot be read is still worth showing.
    private static Thps3Ps2LevelModelFiles? OpenModels(Func<Thps3Ps2LevelModelFiles?> open)
    {
        try
        {
            return open();
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return null;
        }
    }

    // The level's nodes say which pieces of the scene are there when it starts, and its start script creates more.
    private static (LevelNodes? Pieces, Thps3ProQb? Level, Thps3ProQb[] Globals) ReadPieces(QbFile? nodes,
        IReadOnlyList<QbFile> scripts, MeshImportRequest request)
    {
        var token = request.CancellationToken;
        try
        {
            if (nodes is null)
            {
                return (null, null, []);
            }

            var level = new Thps3ProQb(nodes, token);
            var pieces = LevelNodes.ReadThps3(level, request.VisibilityOverrides);
            var globals = scripts.Select(script => new Thps3ProQb(script, token)).ToArray();
            if (pieces is not null && Thps3Ps2ParkRestart.Read(nodes, token)?.TriggerScript is { } start)
            {
                pieces.Start(Thps3Ps2LevelStart.Read(level, globals, start, token));
            }

            return (pieces, level, globals);
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return (null, null, []);
        }
    }

    // The game neither draws nor collides with a piece whose node it hides, nor with an occluder.
    private static HashSet<int> Absent(RwBspWorld world, LevelNodes nodes)
    {
        var absent = new HashSet<int>();
        for (var index = 0; index < world.Sections.Length; index++)
        {
            if (world.Sections[index].RenderInfo?.SectorKey is { } name && nodes.Parts.TryGetValue(name, out var piece) &&
                (piece.IsOccluder || !nodes.IsThere(piece.Gates)))
            {
                absent.Add(index);
            }
        }

        return absent;
    }

    private static IReadOnlyList<Thps3Ps2ParkProp>? ReadStartupProps(MeshImportRequest request, RwBspWorld world,
        Thps3Ps2LevelManifest.Entry? entry, QbFile? nodes)
    {
        var token = request.CancellationToken;
        if (!request.IncludeLevelObjects || entry is null || nodes is null ||
            !RenderWareBspNativeSource.IsFoundryLoad(entry.LevelAssetPath, entry.SkyAssetPath) ||
            Thps3Ps2ParkPropSources.Find(request.Source, entry, token) is not { } dff)
        {
            return null;
        }

        var selected = new List<Thps3Ps2ParkProp>();
        foreach (var prop in Thps3Ps2ParkProps.Read(nodes, dff, token))
        {
            token.ThrowIfCancellationRequested();
            if (!world.Sections.Any(sector => sector.RenderInfo?.SectorKey == prop.NameChecksum))
            {
                selected.Add(prop);
            }
        }
        return Array.AsReadOnly(selected.ToArray());
    }

    private static (Thps3Ps2LevelManifest.Entry? Entry, RenderWareBspNativeSource? Sky, QbFile? Nodes,
        Thps3Ps2ParkLighting? Lighting, IReadOnlyList<QbFile> Scripts, Func<Thps3Ps2LevelModelFiles?>? Models) ReadComposition(AssetSource source, bool includeLevelObjects,
            CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (source is ArchiveAssetSource archive)
            {
                RenderWareBspNativeSource? sky = null;
                QbFile? nodes = null;
                Thps3Ps2ParkLighting? lighting = null;
                IReadOnlyList<QbFile> scripts = [];
                Func<Thps3Ps2LevelModelFiles?>? models = null;
                var entry = Thps3Ps2LevelPackages.Read(archive, skySource =>
                    sky = ReadWorld(new MeshCompanionResolver.SameDirectoryArchiveAssetSource(skySource),
                        skySource.EntryName, null, token), token, readNodes: file => nodes = file,
                    readLighting: includeLevelObjects ? value => lighting = value : null, readScripts: files => scripts = files,
                    readModels: includeLevelObjects ? open => models = () => Thps3Ps2LevelModelFiles.Open(open, token) : null);
                return (entry, sky, nodes, lighting, scripts, models);
            }
            if (source.FileSystemPath is { } path && Thps3Ps2LevelManifest.TryResolve(path, out var loose)
                && loose is not null)
            {
                var sky = loose.SkyBspPath is { } skyPath ? new FileSystemAssetSource(skyPath) : null;
                var nodes = Thps3Ps2ParkRestart.ReadExpandedScript(loose, token);
                return (loose.ManifestEntry, sky is null ? null : ReadWorld(sky, sky.EntryName, null, token), nodes,
                    includeLevelObjects ? Thps3Ps2LevelPackages.ReadExpandedLighting(loose, token) : null,
                    nodes is null ? [] : ReadLooseScripts(loose, token),
                    includeLevelObjects && nodes is not null ? () => Thps3Ps2LevelModelFiles.OpenExpanded(loose, token) : null);
            }
        }
        catch (Exception ex) when (Thps3Ps2ParkCatalog.OptionalFailure(ex))
        {
            // Optional composition failures leave the selected BSP available on its own.
        }
        return (null, null, null, null, [], null);
    }

    private static IReadOnlyList<QbFile> ReadLooseScripts(Thps3Ps2LevelManifest.Resolved level, CancellationToken token)
    {
        try
        {
            return Thps3Ps2LevelScripts.ReadBeside(new FileSystemAssetSource(level.ManifestPath), token);
        }
        catch (Exception failure) when (Thps3Ps2ParkCatalog.OptionalFailure(failure))
        {
            return [];
        }
    }

    private static RenderWareBspNativeSource ReadWorld(AssetSource source, string fileName, string? texturePath,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var world = RwBspFile.Parse(source.ReadBytes());
        var (compatibility, original) = MeshCompanionResolver.BuildRwTextureSources(source, fileName, texturePath, token,
            allowWorldMipmaps: true);
        return new RenderWareBspNativeSource(world, compatibility) { TextureDictionary = original };
    }

    private static void AppendRwBspMaterials(ModelDocument document, RwBspWorld world)
    {
        foreach (var material in world.Materials)
        {
            var renderMaterial = new RenderMaterial
            {
                Name = material.TextureName ?? "rw_material"
            };
            renderMaterial.NativeMetadata.Add(new RwGsAlphaRenderMetadata(
                material.GsAlpha,
                material.GsAlphaFix,
                material.IsAdditive,
                material.IsSubtractive,
                material.IsBlend,
                material.TextureName));
            document.Materials.Add(renderMaterial);
        }
    }
}
