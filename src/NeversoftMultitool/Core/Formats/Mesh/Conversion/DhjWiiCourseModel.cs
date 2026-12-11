// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.ArchiveFs;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Identifies a composed course by its original Wii headzone.</summary>
internal sealed record DhjWiiCourseNativeSource(string HeadZone) : ModelNativeSource(ModelSourceKind.XbxScene);

/// <summary>Composes the authored Wii sections, literal startup objects and original sky.</summary>
internal sealed record DhjWiiCourseModel(ModelDocument Document, IReadOnlyList<string> SourcePackages)
{
    private sealed record ExportLayers(bool IncludeLevelObjects, bool IncludeTerrainCollision,
        IReadOnlyList<string> TextDictionary);

    internal static DhjWiiCourseModel Build(DhjWiiNamedCourseCatalog catalog, DhjWiiGhostCourse course,
        CancellationToken token, bool includeLevelObjects = true, bool includeTerrainCollision = false)
    {
        token.ThrowIfCancellationRequested();
        var document = new ModelDocument
        {
            Name = course.DisplayName,
            SourceKind = ModelSourceKind.XbxScene,
            NativeSource = new DhjWiiCourseNativeSource(course.Zone),
            PreserveVertexNormals = true
        };
        var scene = new ModelScene { Name = course.DisplayName };
        document.Scenes.Add(scene);
        var packages = new List<string>();
        var layers = new ExportLayers(includeLevelObjects, includeTerrainCollision, catalog.TextDictionary);
        var pathComparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seen = new HashSet<string>(pathComparer);
        foreach (var node in catalog.Graph.Reachable(course, token))
        {
            token.ThrowIfCancellationRequested();
            var section = catalog.Graph.OpenSection(node, token);
            if (seen.Add(section.PackagePath))
            {
                if (node.Zone.Equals(course.Zone, StringComparison.OrdinalIgnoreCase))
                {
                    AddStartupLight(document, section, node.Zone, token);
                }

                var firstRoot = scene.RootNodeIndices.Count;
                Append(document, section, node.Zone, sky: false, layers, token);
                GroupSection(document, scene, firstRoot, node.Zone);
                packages.Add(section.PackagePath);
            }
        }

        var sky = DhjWiiZoneSection.OpenSky(catalog.Install, course.Sky, token);
        Append(document, sky, course.Sky, sky: true, layers, token);
        packages.Add(sky.PackagePath);
        return new(document, packages.AsReadOnly());
    }

    private static void AddStartupLight(ModelDocument document, DhjWiiZoneSection head, string zone, CancellationToken token)
    {
        try
        {
            if (DhjWiiCourseLighting.Read(head, token) is { } light)
            {
                document.NativeMetadata.Add(new DhjWiiStartupLightMetadata(zone, light));
            }
        }
        catch (InvalidDataException)
        {
            // A damaged optional script light must not prevent a course geometry export.
        }
    }

    private static void Append(ModelDocument document, DhjWiiZoneSection section, string name, bool sky,
        ExportLayers layers, CancellationToken token)
    {
        using var owner = ArchiveFileSystem.TryOpen(section.PackagePath)
            ?? throw new InvalidDataException($"The original Wii package for '{name}' could not be opened.");
        var backend = ArchiveAssetBackend.TryBorrowLegacy(owner)
            ?? throw new InvalidDataException($"The original Wii package for '{name}' is not an enumerable PAK.");
        var geometry = RetainEntry(backend, section.Scene);
        var texture = RetainEntry(backend, section.Texture);
        var source = new ArchiveAssetSource(backend, geometry);
        var original = NgcSceneFile.ParseForExport(source.ReadBytes(), out var wii, out var coverage);
        if (!wii || !NintendoGeometryTextureParent.TrySelect(source, out var parent) || !ReferenceEquals(parent, texture))
        {
            throw new InvalidDataException($"The Wii section '{name}' no longer owns the recorded GX scene and texture pair.");
        }

        var textures = MeshCompanionResolver.BuildNgcSceneTextureBank(source, name, useArchiveTextureParent: true, bindings: coverage)
            ?? throw new InvalidDataException($"The original Wii texture bank for '{name}' could not be decoded.");
        var prefix = sky ? "sky__" : name + "__";
        var renderScene = original;
        IReadOnlyList<DhjWiiZoneNode> nodes = [];
        if (!sky)
        {
            nodes = DhjWiiZoneNodes.Read(section, token);
            var (terrain, levelObjects) = ClassifyNodes(nodes, name);
            renderScene = DhjWiiStartupPlacement.SelectEmbeddedObjects(original, levelObjects, name, layers.IncludeLevelObjects);
            if (layers.IncludeTerrainCollision)
            {
                DhjWiiTerrainCollision.Append(document, source, original, name, terrain, levelObjects.Keys.ToHashSet(), token);
            }
        }

        var materialStart = MeshModelParser.AppendXbxMaterials(document, renderScene, prefix);
        token.ThrowIfCancellationRequested();
        XbxGeometryWriter.PopulateXbxScene(document, renderScene, textures.ResolveTexture, materialStartIndex: materialStart,
            namePrefix: prefix, primitiveMetadata: sky ? new PsxSkyRenderMetadata(LayerIndex: 0) : null,
            textureNamePrefix: prefix, ngcTextures: textures);
        token.ThrowIfCancellationRequested();
        if (!sky && layers.IncludeLevelObjects)
        {
            DhjWiiStartupModels.Append(document, backend, name, nodes, layers.TextDictionary, token);
        }
    }

    private static (HashSet<uint> Terrain, Dictionary<uint, DhjWiiZoneNode> LevelObjects) ClassifyNodes(
        IReadOnlyList<DhjWiiZoneNode> nodes, string zone)
    {
        var objectClass = Key.HashLower("LevelObject");
        var terrain = new HashSet<uint>();
        var levelObjects = new Dictionary<uint, DhjWiiZoneNode>();
        foreach (var node in nodes)
        {
            if (node.Name is not uint name)
            {
                continue;
            }
            if (node.Class == objectClass)
            {
                if (!levelObjects.TryAdd(name, node))
                {
                    throw new InvalidDataException($"Wii zone '{zone}' has duplicate moving object {name:X8}.");
                }
            }
            else if (node.Class.HasValue)
            {
                // The retail scene assigns COL geometry before the LevelObject path clones its sector.
                // Other authored node classes can own baked colliders, which still have to pass the GX bounds check.
                terrain.Add(name);
            }
        }
        if (terrain.Overlaps(levelObjects.Keys))
        {
            throw new InvalidDataException($"Conflicting terrain and object classes in Wii zone '{zone}'.");
        }
        return (terrain, levelObjects);
    }

    private static ArchiveEntry RetainEntry(ArchiveAssetBackend backend, ArchiveEntry selected)
    {
        var matches = backend.Entries.Where(entry => entry.PakTypeHash == selected.PakTypeHash &&
            entry.PakAssetChecksum == selected.PakAssetChecksum && entry.PakParentChecksum == selected.PakParentChecksum &&
            entry.Offset == selected.Offset && entry.Size == selected.Size && !entry.InCompanion).Take(2).ToArray();
        return matches is [var entry] ? entry :
            throw new InvalidDataException("The original Wii zone changed between course selection and opening.");
    }

    private static void GroupSection(ModelDocument document, ModelScene scene, int firstRoot, string name)
    {
        var count = scene.RootNodeIndices.Count - firstRoot;
        if (count == 0)
        {
            return;
        }

        var group = new ModelNode { Name = name };
        group.ChildNodeIndices.AddRange(scene.RootNodeIndices.GetRange(firstRoot, count));
        scene.RootNodeIndices.RemoveRange(firstRoot, count);
        scene.RootNodeIndices.Add(document.Nodes.Count);
        document.Nodes.Add(group);
    }
}
