using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads each authored world and its dictionary in its own source namespace.</summary>
internal static class RwBspModelParser
{
    internal static ModelDocument Parse(MeshImportRequest request)
    {
        var (entry, skyWorld, nodes, lighting) = ReadComposition(request.Source, request.IncludeLevelObjects,
            request.CancellationToken);
        var source = entry is not null && request.Source is ArchiveAssetSource archived
            ? new MeshCompanionResolver.SameDirectoryArchiveAssetSource(archived) : request.Source;
        var main = ReadWorld(source, request.FileName, request.TexturePath, request.CancellationToken) with { Sky = skyWorld };
        main = main.PrepareStaticLoad(entry, request.CancellationToken);
        var startupProps = ReadStartupProps(request, main.World, entry, nodes);
        if (startupProps is not null)
        {
            main = main with { StartupProps = startupProps, StartupLighting = lighting };
        }

        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.RenderWareBsp, main);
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
            textureNamePrefix: main.Sky is null ? null : "level__", cancellationToken: request.CancellationToken);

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
        }
        return document;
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
        Thps3Ps2ParkLighting? Lighting) ReadComposition(AssetSource source, bool includeLevelObjects, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (source is ArchiveAssetSource archive)
            {
                RenderWareBspNativeSource? sky = null;
                QbFile? nodes = null;
                Thps3Ps2ParkLighting? lighting = null;
                var entry = Thps3Ps2LevelPackages.Read(archive, skySource =>
                    sky = ReadWorld(new MeshCompanionResolver.SameDirectoryArchiveAssetSource(skySource),
                        skySource.EntryName, null, token), token, readNodes: file => nodes = file,
                    readLighting: includeLevelObjects ? value => lighting = value : null);
                return (entry, sky, nodes, lighting);
            }
            if (source.FileSystemPath is { } path && Thps3Ps2LevelManifest.TryResolve(path, out var loose)
                && loose is not null)
            {
                var sky = loose.SkyBspPath is { } skyPath ? new FileSystemAssetSource(skyPath) : null;
                return (loose.ManifestEntry, sky is null ? null : ReadWorld(sky, sky.EntryName, null, token),
                    Thps3Ps2ParkRestart.ReadExpandedScript(loose, token),
                    includeLevelObjects ? Thps3Ps2LevelPackages.ReadExpandedLighting(loose, token) : null);
            }
        }
        catch (Exception ex) when (Thps3Ps2ParkCatalog.OptionalFailure(ex))
        {
            // Optional composition failures leave the selected BSP available on its own.
        }
        return (null, null, null, null);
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
