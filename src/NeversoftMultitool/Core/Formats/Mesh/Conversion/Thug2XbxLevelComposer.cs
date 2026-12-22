// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Composes the same authored THUG2 main, sky and separate texture banks from loose or retained PRX sources.</summary>
internal static class Thug2XbxLevelComposer
{
    /// <summary>Borrowed inputs remain under the request's source lease until all decoded document data is owned.</summary>
    internal sealed record Sources(AssetSource Level, AssetSource? Sky, AssetSource LevelTextures,
        AssetSource? SkyTextures, Thug2XbxLevelCompositionMetadata Metadata);

    /// <summary>Resolves only the exact original manifest owner; no source is reopened through an extracted mirror.</summary>
    /// <param name="source">The caller-retained main scene.</param>
    /// <param name="inputs">Borrowed authored inputs on success.</param>
    /// <param name="token">Cancels owner validation.</param>
    /// <returns>Whether the selected source has a complete main/sky ownership proof.</returns>
    internal static bool TryResolve(AssetSource source, out Sources? inputs, CancellationToken token)
    {
        inputs = null;
        token.ThrowIfCancellationRequested();
        if (source.FileSystemPath is { } path && Thug2XbxLevelManifest.TryResolve(path, out var loose, token)
            && loose is not null)
        {
            var layout = loose.SourceLayout switch
            {
                Thug2XbxLevelManifest.Layout.XboxExtractedPre => "xbox_pre",
                Thug2XbxLevelManifest.Layout.WindowsExtractedPre => "windows_pre",
                Thug2XbxLevelManifest.Layout.WindowsDirect => "windows_direct",
                _ => throw new ArgumentOutOfRangeException(nameof(source))
            };
            inputs = new Sources(source, new FileSystemAssetSource(loose.SkyScenePath),
                new FileSystemAssetSource(loose.LevelTexturePath), new FileSystemAssetSource(loose.SkyTexturePath),
                new Thug2XbxLevelCompositionMetadata(layout, loose.BuildLabel, loose.ManifestEntry.StructureName,
                    Path.GetFileName(loose.LevelScenePath), Path.GetFileName(loose.SkyScenePath), loose.IsNetworkVariant));
            return true;
        }
        if (source is ArchiveAssetSource packed && Thug2XbxPackedParkCatalog.TryResolve(packed, out var owned, token)
            && owned is not null)
        {
            inputs = FromPacked(owned);
            return true;
        }

        inputs = OfDisney(source);
        return inputs is not null;
    }

    private static Sources? OfDisney(AssetSource source)
    {
        var isGameCube = source.EntryName.EndsWith(".ngc", StringComparison.OrdinalIgnoreCase);
        var (scene, texture) = isGameCube ? (".scn.ngc", ".tex.ngc") : (".scn.xbx", ".tex.xbx");
        if (DisneyLevelLayers.TryFind(source, scene, texture) is not { } layers ||
            source.TryReadCompanion(layers.LevelName + texture) is not { } textures)
        {
            return null;
        }

        var name = layers.LevelName + texture;
        return new Sources(source, layers.Sky, new BufferedAssetSource(name, name, textures), layers.SkyTextures,
            new Thug2XbxLevelCompositionMetadata(isGameCube ? "gamecube_disney" : "xbox_disney",
                isGameCube ? "disney_gamecube_final" : "disney_xbox_final", layers.StructureName,
                Path.GetFileName(source.EntryName), layers.Sky?.EntryName, false));
    }

    /// <summary>Projects the exact borrowed packed sources into the shared composition contract.</summary>
    /// <param name="owned">The catalog-validated sources from one retained PRX.</param>
    /// <returns>Borrowed scene/texture banks and their matching composition identity.</returns>
    internal static Sources FromPacked(Thug2XbxPackedParkCatalog.Resolved owned) =>
        new(owned.LevelSource, owned.SkySource, owned.LevelTextureSource, owned.SkyTextureSource,
            new Thug2XbxLevelCompositionMetadata("xbox_prx", "thug2_xbox_final_packed_prx",
                owned.Park.StructureName, owned.LevelSource.EntryName, owned.SkySource.EntryName, false));

    /// <summary>Publishes a complete sky-first document, retaining the original standalone fallback on source failure.</summary>
    /// <param name="request">The ordinary import settings and retained source.</param>
    /// <param name="levelScene">The already parsed selected main.</param>
    /// <param name="document">The complete composed document, never a partially appended result.</param>
    /// <returns>Whether both authored scene layers produced geometry.</returns>
    internal static bool TryCompose(MeshImportRequest request, XbxScene.XbxScene levelScene, out ModelDocument document)
    {
        document = null!;
        try
        {
            var token = request.CancellationToken;
            if (!TryResolve(request.Source, out var inputs, token) || inputs is null) return false;
            var skyScene = inputs.Sky is null ? null : XbxSceneFile.Parse(inputs.Sky.ReadBytes());
            token.ThrowIfCancellationRequested();
            var skyTextures = inputs.SkyTextures is null ? null : MeshCompanionResolver.BuildXbxSceneTextureProvider(inputs.SkyTextures, token);
            var levelTextures = MeshCompanionResolver.BuildXbxSceneTextureProvider(inputs.LevelTextures, token);
            if (levelTextures is null || skyScene is not null && skyTextures is null) return false;

            var composed = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.XbxScene,
                new XbxSceneNativeSource(levelScene, levelTextures)).CountInto(request);
            // Separate names preserve both banks even when their authored material or texture checksums coincide.
            if (skyScene is not null)
            {
                var skyMaterialStart = MeshModelParser.AppendXbxMaterials(composed, skyScene, "sky__");
                XbxGeometryWriter.PopulateXbxScene(composed, skyScene, skyTextures, request.WorldzoneScale,
                    materialStartIndex: skyMaterialStart, namePrefix: "sky__",
                    primitiveMetadata: new PsxSkyRenderMetadata(LayerIndex: 0), textureNamePrefix: "sky__");
                if (composed.TriangleCount <= 0) return false;
            }

            token.ThrowIfCancellationRequested();
            var skyTriangles = composed.TriangleCount;
            var levelMaterialStart = MeshModelParser.AppendXbxMaterials(composed, levelScene, "level__");
            var skeleton = MeshModelParser.ResolveExplicitXbxSkeleton(request, XbxMeshSkeletonDomain.Legacy);
            var nodes = LevelNodes.TryRead(request.Source, request.VisibilityOverrides, token);
            XbxGeometryWriter.PopulateXbxScene(composed, levelScene, levelTextures, request.WorldzoneScale,
                skeleton, levelMaterialStart, "level__", textureNamePrefix: "level__",
                sectorOverrides: nodes is null ? null : LevelParts.Place(nodes, levelScene, composed));
            if (composed.TriangleCount <= skyTriangles) return false;
            if (nodes is not null)
            {
                LevelModels.Append(composed, nodes, request.Source, token, request.WorldzoneScale);
                LevelPeople.Append(composed, nodes, request.Source, token, request.WorldzoneScale);
            }

            token.ThrowIfCancellationRequested();
            composed.NativeMetadata.Add(inputs.Metadata);
            document = composed;
            return true;
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (IsOptionalFailure(error))
        {
            // Failed input retirement is not optional: its owner must remain reachable by the caller.
            return false;
        }
    }

    /// <summary>Checks the original optional-enrichment failure set without swallowing retained input cleanup.</summary>
    /// <param name="error">The original input or decoding failure.</param>
    /// <returns>Whether the failure may omit optional enrichment without losing cleanup authority.</returns>
    internal static bool IsOptionalFailure(Exception error) => ArchiveFileSystem.IsUnmarkedInputFailure(error) &&
        error is InvalidDataException or IOException or UnauthorizedAccessException or OverflowException
            or ArgumentException or IndexOutOfRangeException or KeyNotFoundException or NotSupportedException;
}
