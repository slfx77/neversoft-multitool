// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Geom;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     Builds an American Wasteland zone of the Windows version from its package: the level, with its movable objects in their
///     places, and the cars, props and shared items that its nodes put there.
/// </summary>
/// <remarks>
///     The nodes, the names of the files and the order of the package are those of the PS2 version. Only the geometry and the
///     textures differ: each scene has its textures in the file in front of it.
/// </remarks>
internal static class ThawPcWorldzoneComposer
{
    private static readonly uint TextureType = QbKey.QbKey.HashLower(".tex");
    private static readonly uint ObjectTextureType = QbKey.QbKey.HashLower(".stex");

    /// <summary>Whether a file is named like a package of the Windows version.</summary>
    internal static bool IsCandidate(string fileName) =>
        fileName.EndsWith(Detection.MeshTypeDetector.PcWorldzoneSuffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>Reads a zone.</summary>
    /// <param name="request">The package and the viewer's choices.</param>
    /// <returns>The zone.</returns>
    /// <exception cref="InvalidDataException">The package has no level.</exception>
    internal static ModelDocument Compose(MeshImportRequest request)
    {
        var token = request.CancellationToken;
        var package = request.Source.ReadBytes();
        var entries = PakArchive.GetTypedEntries(package, sourceName: request.Source.EntryName);
        var scenes = ReadLevels(package, entries, token);
        if (scenes.Count == 0)
        {
            throw new InvalidDataException("The package has no level geometry of the Windows version of American Wasteland.");
        }

        var main = scenes.MaxBy(static scene => scene.Scene.Sectors.Length)!;
        var document = ModelDocument.CreateNative(request.OutputStem, ModelSourceKind.XbxScene,
            new XbxSceneNativeSource(main.Scene, main.Textures)).CountInto(request);
        var isNetwork = request.Source.EntryName.Contains("_net.", StringComparison.OrdinalIgnoreCase);
        var gates = Ps2WorldzoneQbObjectResolver.ResolveLevelGeometryGates(package, entries, token);
        var nodes = Ps2WorldzonePlacedModels.Read(package, entries, token);
        var models = FindModels(request.Source, package, entries, nodes.Models, token);
        var people = Ps2WorldzonePeds.Read(package, entries, token);
        var visibility = new Ps2WorldzoneVisibility(document,
            [.. gates.Where(gate => !nodes.Copies.ContainsKey(gate.Key)).Select(static gate => gate.Value)], [.. models.Select(static model => model.Nodes)],
            request.VisibilityOverrides, isNetwork, token, people.Select(static person => person.Gates), request.Source);

        AppendSky(document, WorldzoneSky.TryRead(request.Source, package, entries, request.WorldzoneTimeOfDay, token), request.WorldzoneScale, token);
        foreach (var level in scenes)
        {
            token.ThrowIfCancellationRequested();
            AppendLevel(document, level, nodes, name => IsShown(name, gates, visibility, request.WorldzoneTimeOfDay), request.WorldzoneScale);
        }

        foreach (var model in models)
        {
            token.ThrowIfCancellationRequested();
            if (visibility.Places(model.Nodes) is { Count: > 0 } places)
            {
                AppendModel(document, model.Files, Path.GetFileName(model.Nodes.Model.Replace('\\', '/')), model.Nodes.Parts, places,
                    request.WorldzoneScale);
            }
        }

        foreach (var (offset, prop) in Ps2WorldzoneQbObjectResolver.Resolve(package, entries, isNetwork).OrderBy(static prop => prop.Key))
        {
            token.ThrowIfCancellationRequested();
            var index = entries.FindIndex(entry => entry.Entry.Offset == offset);
            if (prop.Instances.Count > 0 && ReadScene(package, entries, index) is { } scene)
            {
                AppendModel(document, scene, prop.OwnerName, null,
                    [.. prop.Instances.Select(static instance => (instance.Position, instance.Rotation))], request.WorldzoneScale);
            }
        }

        Ps2WorldzonePeople.Append(document, request.Source, package, entries, people, visibility, request.VisibilityOverrides,
            request.WorldzoneScale, token);
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        WorldzoneRooms.Append(document, request);
        return document;
    }

    private static List<SceneFiles> ReadLevels(byte[] package, List<(uint TypeHash, ArchiveEntry Entry)> entries, CancellationToken token)
    {
        var levels = new List<SceneFiles>();
        for (var i = 0; i < entries.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            if (entries[i].TypeHash == Ps2WorldzoneDetection.WorldzoneLevelMdlTypeHash &&
                ReadScene(package, entries, i) is { Scene.Sectors.Length: > 0 } level)
            {
                levels.Add(level);
            }
        }

        return levels;
    }

    private static void AppendSky(ModelDocument document, WorldzoneSky? home, float scale, CancellationToken token)
    {
        if (home is not { Package: { } source })
        {
            return;
        }

        var package = source.ReadBytes();
        foreach (var sky in ReadLevels(package, PakArchive.GetTypedEntries(package, sourceName: source.EntryName), token))
        {
            XbxGeometryWriter.PopulateXbxScene(document, sky.Scene, home.Tint(sky.Textures), scale,
                materialStartIndex: MeshModelParser.AppendXbxMaterials(document, sky.Scene, "sky__"), namePrefix: "sky__",
                primitiveMetadata: new PsxSkyRenderMetadata(LayerIndex: 0), textureNamePrefix: "sky__");
        }
    }

    // The zone's own models, and those that every zone shares.
    private static List<Model> FindModels(AssetSource zone, byte[] package, List<(uint TypeHash, ArchiveEntry Entry)> entries,
        IReadOnlyList<Ps2WorldzonePlacedModels.PlacedModel> placed, CancellationToken token)
    {
        var models = new List<Model>();
        var missing = new List<Ps2WorldzonePlacedModels.PlacedModel>();
        foreach (var model in placed)
        {
            if (model.Geometry is null)
            {
                missing.Add(model);
            }
            else if (ReadScene(package, entries, IndexOf(entries, model.Geometry)) is { } files)
            {
                models.Add(new Model(model, files));
            }
        }

        if (missing.Count == 0 || Ps2WorldzoneInstall.FromZone(zone, token) is not { } install)
        {
            return models;
        }

        foreach (var place in Ps2WorldzoneSharedModels.Places)
        {
            if (install.Find(place, token) is not { } source)
            {
                continue;
            }

            var shared = source.ReadBytes();
            var files = PakArchive.GetTypedEntries(shared, sourceName: source.EntryName);
            for (var i = missing.Count - 1; i >= 0; i--)
            {
                if (Ps2WorldzonePlacedModels.FindGeometry(files, missing[i].Model) is { } geometry &&
                    ReadScene(shared, files, IndexOf(files, geometry)) is { } found)
                {
                    models.Add(new Model(missing[i], found));
                    missing.RemoveAt(i);
                }
            }
        }

        return models;
    }

    private static int IndexOf(List<(uint TypeHash, ArchiveEntry Entry)> entries, ArchiveEntry entry) =>
        entries.FindIndex(file => file.Entry.Offset == entry.Offset);

    private static SceneFiles? ReadScene(byte[] package, List<(uint TypeHash, ArchiveEntry Entry)> entries, int index)
    {
        if (index < 0 || !Ps2WorldzoneQbObjectResolver.TryReadEntry(package, entries[index].Entry, out var data) ||
            !ThawSceneFile.IsThawScene(data))
        {
            return null;
        }

        var textures = entries.FindLastIndex(index, entry => entry.TypeHash == TextureType || entry.TypeHash == ObjectTextureType);
        return new SceneFiles(ThawSceneFile.Parse(data),
            textures >= 0 && Ps2WorldzoneQbObjectResolver.TryReadEntry(package, entries[textures].Entry, out var bank)
                ? MeshCompanionResolver.DecodeXbxSceneTextureProvider(bank, false)
                : null);
    }

    private static bool IsShown(uint name, IReadOnlyDictionary<uint, Ps2WorldzoneNodeGates> gates, Ps2WorldzoneVisibility visibility,
        WorldzoneTimeOfDay time)
    {
        if (!gates.TryGetValue(name, out var gate))
        {
            return true;
        }

        if (visibility.ExcludePartReason(gate) is not null)
        {
            return false;
        }

        var layer = Ps2GeomRenderSemantics.ClassifyWorldzoneRenderLayer(name, gate);
        return time switch
        {
            WorldzoneTimeOfDay.All => true,
            WorldzoneTimeOfDay.Night => layer != Ps2GeomRenderLayer.DayOverlay,
            _ => layer != Ps2GeomRenderLayer.NightOverlay
        };
    }

    private static void AppendLevel(ModelDocument document, SceneFiles level, Ps2WorldzonePlacedModels.Placements nodes,
        Func<uint, bool> isShown, float scale)
    {
        var places = new Dictionary<XbxSector, Matrix4x4?>(ReferenceEqualityComparer.Instance);
        foreach (var sector in level.Scene.Sectors)
        {
            if (!isShown(sector.Checksum) || nodes.Copies.ContainsKey(sector.Checksum))
            {
                places[sector] = null;
            }
            else if (nodes.Objects.TryGetValue(sector.Checksum, out var node))
            {
                places[sector] = Place(node.Position, node.Rotation);
            }
        }

        var materials = MeshModelParser.AppendXbxMaterials(document, level.Scene, "level__");
        Populate(document, level, materials, "level__", places, scale);

        // What is copied stands only where its copies are.
        foreach (var sector in level.Scene.Sectors)
        {
            if (nodes.Copies.TryGetValue(sector.Checksum, out var all) && all.Where(copy => isShown(copy.Name)).ToList() is { Count: > 0 } copies)
            {
                var alone = level.Scene.Sectors.ToDictionary(static other => other, static _ => (Matrix4x4?)null,
                    (IEqualityComparer<XbxSector>)ReferenceEqualityComparer.Instance);
                alone[sector] = Matrix4x4.Identity;
                Repeat(document, [.. copies.Select(static copy => copy.Place)], scale,
                    () => Populate(document, level, materials, "level__", alone, scale));
            }
        }
    }

    private static void AppendModel(ModelDocument document, SceneFiles model, string name, IReadOnlyDictionary<uint, Matrix4x4>? parts,
        IReadOnlyList<(Vector3 Position, Quaternion Rotation)> places, float scale)
    {
        if (parts is not null && !Array.TrueForAll(model.Scene.Sectors, sector => parts.ContainsKey(sector.Checksum)))
        {
            return;
        }

        var prefix = name + "__";
        var materials = MeshModelParser.AppendXbxMaterials(document, model.Scene, prefix);
        var firstMesh = document.Meshes.Count;
        Repeat(document, [.. places.Select(static place => Place(place.Position, place.Rotation))], scale,
            () => Populate(document, model, materials, prefix, model.Scene.Sectors.ToDictionary(static sector => sector,
                sector => (Matrix4x4?)(parts is null ? Matrix4x4.Identity : parts[sector.Checksum]),
                (IEqualityComparer<XbxSector>)ReferenceEqualityComparer.Instance), scale));
        SolidModelFaces.Split(document, firstMesh);
    }

    // Everything that is added once around its own origin stands in each place, with the same meshes.
    private static void Repeat(ModelDocument document, IReadOnlyList<Matrix4x4> places, float scale, Action add)
    {
        var firstNode = document.Nodes.Count;
        var roots = document.Scenes[0].RootNodeIndices;
        var firstRoot = roots.Count;
        add();
        var added = document.Nodes.Skip(firstNode).ToArray();
        document.Nodes.RemoveRange(firstNode, added.Length);
        roots.RemoveRange(firstRoot, roots.Count - firstRoot);
        foreach (var place in places)
        {
            var scaled = place;
            scaled.Translation *= scale;
            foreach (var node in added)
            {
                ModelDocumentGeometryAdapter.AddMeshNode(document, node.Name, node.MeshIndex!.Value, node.Transform * scaled);
            }
        }
    }

    private static void Populate(ModelDocument document, SceneFiles files, int materials, string prefix,
        IReadOnlyDictionary<XbxSector, Matrix4x4?> places, float scale) =>
        XbxGeometryWriter.PopulateXbxScene(document, files.Scene, files.Textures, scale, materialStartIndex: materials,
            namePrefix: prefix, textureNamePrefix: prefix, sectorOverrides: places);

    private static Matrix4x4 Place(Vector3 position, Quaternion rotation) =>
        Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);

    /// <summary>A scene and the textures in front of it.</summary>
    private sealed record SceneFiles(XbxScene.XbxScene Scene, MeshChecksumTextureResolver? Textures);

    /// <summary>A model that nodes name by its file.</summary>
    private sealed record Model(Ps2WorldzonePlacedModels.PlacedModel Nodes, SceneFiles Files);
}
