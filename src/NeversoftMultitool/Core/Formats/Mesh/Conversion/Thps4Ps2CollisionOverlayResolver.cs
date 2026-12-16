using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static partial class CollisionOverlayResolver
{
    internal static bool TryReadThps4Ps2Collision(
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken,
        out Thps4Ps2LevelManifest.CollisionResolved? composition,
        out IReadOnlyList<Thps4Ps2CollisionComponent>? components)
    {
        composition = null;
        components = null;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (source.FileSystemPath is not { } scenePath
                || !Path.GetFileName(source.EntryName).Equals(
                    Path.GetFileName(sceneFileName), StringComparison.OrdinalIgnoreCase)
                || !Thps4Ps2LevelManifest.TryResolveCollision(
                    scenePath, out var resolved, cancellationToken)
                || resolved == null)
            {
                return false;
            }

            var entry = resolved.Composition.ManifestEntry;
            var parsed = new List<Thps4Ps2CollisionComponent>(2);
            var main = ReadThps4Ps2CollisionComponent(
                entry.LevelName,
                resolved.Composition.LevelScenePath,
                resolved.MainPackagePath,
                entry.OuterShellName != null,
                cancellationToken);
            if (main == null)
            {
                return false;
            }

            parsed.Add(main);
            if (entry.OuterShellName != null)
            {
                if (resolved.Composition.OuterShellScenePath == null
                    || resolved.OuterShellPackagePath == null)
                {
                    return false;
                }

                var shell = ReadThps4Ps2CollisionComponent(
                    entry.OuterShellName,
                    resolved.Composition.OuterShellScenePath,
                    resolved.OuterShellPackagePath,
                    false,
                    cancellationToken);
                if (shell == null)
                {
                    return false;
                }

                parsed.Add(shell);
            }

            cancellationToken.ThrowIfCancellationRequested();
            composition = resolved;
            components = parsed;
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            return false;
        }
    }

    private static Thps4Ps2CollisionComponent? ReadThps4Ps2CollisionComponent(
        string owner,
        string renderPath,
        string packagePath,
        bool isDictionary,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var package = File.ReadAllBytes(packagePath);
        cancellationToken.ThrowIfCancellationRequested();
        var renderBytes = File.ReadAllBytes(renderPath);
        return ReadThps4Ps2CollisionComponent(owner, renderBytes, package,
            Path.GetFileName(packagePath), isDictionary, cancellationToken);
    }

    /// <summary>Admits detached package/render bytes using the same v8 and sector proof for both source forms.</summary>
    internal static Thps4Ps2CollisionComponent? ReadThps4Ps2CollisionComponent(
        string owner, byte[] renderBytes, byte[] package, string packageName,
        bool isDictionary, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var entryPath = $"Levels/{owner}/{owner}.col.ps2";
        var payload = Thps4Ps2CollisionPackage.Read(package, entryPath, cancellationToken);
        // The existing v8 reader already requires full vertex/face partitions,
        // finite coordinates, object-local indices, and the complete BSP tail.
        var collision = ColFile.Parse(payload);
        cancellationToken.ThrowIfCancellationRequested();
        if (collision.Version != 8 || !HasRenderableTriangle(collision, cancellationToken))
        {
            return null;
        }

        cancellationToken.ThrowIfCancellationRequested();
        var renderScene = Ps2GeomFile.Parse(renderBytes);
        if (!Thps4Ps2CollisionAlignment.Matches(
                renderBytes, renderScene, collision, out var matchedObjects, cancellationToken))
        {
            return null;
        }

        return new Thps4Ps2CollisionComponent(
            owner,
            $"{packageName}::{entryPath}",
            isDictionary,
            collision,
            matchedObjects)
        {
            RenderScene = renderScene
        };
    }

    private static bool TryPopulateThps4Ps2(
        ModelDocument document,
        AssetSource source,
        string sceneFileName,
        CancellationToken cancellationToken)
    {
        DocumentMutationSnapshot? mutation = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (document.SourceKind != ModelSourceKind.Ps2Geom
                || document.NativeSource is not Ps2GeomNativeSource native
                || document.NativeMetadata.OfType<Thps4Ps2CollisionOverlayMetadata>().Any()
                || !Thps4Ps2CollisionSources.TryRead(source, sceneFileName, cancellationToken,
                    out var composition, out var components)
                || composition == null || components == null || components.Count == 0
                || !HasMatchingThps4Ps2Composition(document, composition)
                || !HasMatchingThps4Ps2NativeScene(native.Scene, components[0].RenderScene, cancellationToken))
            {
                return false;
            }

            // All ownership, packages, full COL geometry and same-object bounds
            // are verified before the first document write. Editor dictionary
            // and shell succeed or roll back together, retaining each provenance.
            mutation = DocumentMutationSnapshot.Capture(document);
            foreach (var component in components)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var before = CountDocumentTriangles(document);
                var collision = component == components[0]
                    ? LevelParts.Place(component.Scene, composition.Main, document, cancellationToken)
                    : component.Scene;
                CollisionGeometryWriter.PopulateCollision(document, collision,
                    true, cancellationToken: cancellationToken);
                var added = CountDocumentTriangles(document) - before;
                if (added <= 0)
                {
                    mutation.Value.Restore(document);
                    return false;
                }

                document.NativeMetadata.Add(new CollisionOverlayRenderMetadata(
                    component.CompanionName, collision.Objects.Length, added));
                document.NativeMetadata.Add(new Thps4Ps2CollisionOverlayMetadata(
                    composition.Definition.StructureName,
                    component.OwnerName, component.CompanionName,
                    component.IsDictionary, component.MatchedRenderObjects));
            }

            cancellationToken.ThrowIfCancellationRequested();
            return true;
        }
        catch (OperationCanceledException)
        {
            mutation?.Restore(document);
            throw;
        }
        catch (Exception ex) when (IsOptionalCollisionFailure(ex))
        {
            mutation?.Restore(document);
            return false;
        }
    }

    private static bool HasMatchingThps4Ps2Composition(
        ModelDocument document, Thps4Ps2LevelSources composition)
    {
        var metadata = document.NativeMetadata.OfType<Thps4Ps2LevelCompositionMetadata>().ToArray();
        return metadata.Length == 1
               && metadata[0].StructureName == composition.Definition.StructureName
               && string.Equals(metadata[0].LevelSceneName, composition.Main.EntryName,
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(metadata[0].SkySceneName, composition.Sky?.EntryName,
                   StringComparison.OrdinalIgnoreCase)
               && string.Equals(metadata[0].OuterShellSceneName, composition.Shell?.EntryName,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasMatchingThps4Ps2NativeScene(
        Ps2GeomScene documentScene, Ps2GeomScene sourceScene, CancellationToken cancellationToken)
    {
        if (documentScene.Leaves.Count != sourceScene.Leaves.Count)
        {
            return false;
        }

        for (var index = 0; index < sourceScene.Leaves.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var documentLeaf = documentScene.Leaves[index];
            var sourceLeaf = sourceScene.Leaves[index];
            if (documentLeaf.Checksum != sourceLeaf.Checksum || documentLeaf.Flags != sourceLeaf.Flags
                                                             || documentLeaf.BoundingSphere != sourceLeaf.BoundingSphere
                                                             || documentLeaf.Vertices.Length !=
                                                             sourceLeaf.Vertices.Length)
            {
                return false;
            }

            for (var vertex = 0; vertex < sourceLeaf.Vertices.Length; vertex++)
            {
                if ((vertex & 0xFFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                if (documentLeaf.Vertices[vertex].Position != sourceLeaf.Vertices[vertex].Position)
                {
                    return false;
                }
            }
        }

        return true;
    }
}
