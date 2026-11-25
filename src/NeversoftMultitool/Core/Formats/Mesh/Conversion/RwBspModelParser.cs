using NeversoftMultitool.Core.Formats.Mesh.RenderWare;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Reads each authored world and its dictionary in its own source namespace.</summary>
internal static class RwBspModelParser
{
    internal static ModelDocument Parse(MeshImportRequest request)
    {
        var (entry, skyWorld, restart) = ReadComposition(request.Source, request.CancellationToken);
        var source = entry is not null && request.Source is ArchiveAssetSource archived
            ? new MeshCompanionResolver.SameDirectoryArchiveAssetSource(archived) : request.Source;
        var main = ReadWorld(source, request.FileName, request.TexturePath, request.CancellationToken) with { Sky = skyWorld };
        main = main.PrepareStaticLoad(entry, request.CancellationToken);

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
                PlayerOneRestart = restart
            });
            if (entry.BackgroundColor is { } backdrop)
            {
                document.NativeMetadata.Add(new PsxSkyBackdropMetadata(backdrop));
            }
        }
        return document;
    }

    private static (Thps3Ps2LevelManifest.Entry? Entry, RenderWareBspNativeSource? Sky, Thps3Ps2ParkRestart? Restart)
        ReadComposition(AssetSource source, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            if (source is ArchiveAssetSource archive)
            {
                RenderWareBspNativeSource? sky = null;
                Thps3Ps2ParkRestart? restart = null;
                var entry = Thps3Ps2LevelPackages.Read(archive, skySource =>
                    sky = ReadWorld(new MeshCompanionResolver.SameDirectoryArchiveAssetSource(skySource),
                        skySource.EntryName, null, token), token, node => restart = node);
                return (entry, sky, restart);
            }
            if (source.FileSystemPath is { } path && Thps3Ps2LevelManifest.TryResolve(path, out var loose)
                && loose is not null)
            {
                var sky = loose.SkyBspPath is { } skyPath ? new FileSystemAssetSource(skyPath) : null;
                return (loose.ManifestEntry, sky is null ? null : ReadWorld(sky, sky.EntryName, null, token),
                    Thps3Ps2ParkRestart.ReadExpanded(loose, token));
            }
        }
        catch (Exception ex) when (Thps3Ps2ParkCatalog.OptionalFailure(ex))
        {
            // Optional composition failures leave the selected BSP available on its own.
        }
        return (null, null, null);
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
