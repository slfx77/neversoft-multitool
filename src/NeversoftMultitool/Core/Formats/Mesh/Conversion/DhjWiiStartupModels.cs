// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using ConsoleScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Places vehicles at the original Wii node initialization pose, before trigger scripts and motion updates.</summary>
internal static class DhjWiiStartupModels
{
    private static readonly uint Vehicle = Key.HashLower("Vehicle");
    private static readonly uint ModelType = Key.HashLower(".mdl");
    private static readonly uint TextureType = Key.HashLower(".stex");

    internal static void Append(ModelDocument document, ArchiveAssetBackend owner, string zone,
        IReadOnlyList<DhjWiiZoneNode> nodes, IReadOnlyList<string> names, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (owner.Type != ArchiveAssetType.Pak || !DhjWiiZoneSection.IsZone(zone) ||
            !Path.GetFileName(owner.ArchivePath).Equals(zone + ".pak.ngc", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"The vehicle nodes require the original Wii zone package for '{zone}'.");
        }
        var models = new Dictionary<uint, (string Path, List<ModelNode> Parts)>();
        foreach (var node in nodes)
        {
            token.ThrowIfCancellationRequested();
            if (node.Class != Vehicle || node.CreatedAtStart != true ||
                node.ModelStringIndex is not uint index)
            {
                continue;
            }
            if (node.Name is not uint name || index >= names.Count ||
                AssetSource.NormalizeRelativeCompanionPath(names[(int)index]) is not { } path ||
                !path.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Invalid Wii vehicle model declaration in '{zone}' at node {node.Index}.");
            }
            var transform = DhjWiiStartupPlacement.ReadTransform(node, zone);
            var key = Key.HashLower("models\\" + path.Replace('/', '\\'));
            if (!models.TryGetValue(key, out var model))
            {
                var prefix = $"{zone}__{Path.GetFileNameWithoutExtension(path)}_{key:X8}__";
                model = (path, ReadParts(document, owner, key, prefix, token));
                models.Add(key, model);
            }
            else if (!model.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException($"Distinct Wii vehicle model paths share key {key:X8} in '{zone}'.");
            }

            var placement = new ModelNode { Name = $"{zone}__startup_vehicle_{node.Index}_{name:X8}", Transform = transform };
            foreach (var part in model.Parts)
            {
                placement.ChildNodeIndices.Add(document.Nodes.Count);
                document.Nodes.Add(new ModelNode
                {
                    Name = $"{placement.Name}__{part.Name}",
                    Transform = part.Transform,
                    MeshIndex = part.MeshIndex
                });
            }
            document.Scenes[0].RootNodeIndices.Add(document.Nodes.Count);
            document.Nodes.Add(placement);
        }
    }

    private static List<ModelNode> ReadParts(ModelDocument document, ArchiveAssetBackend owner, uint key,
        string prefix, CancellationToken token)
    {
        var model = Member(owner, key, ModelType);
        var bank = Member(owner, model.PakParentChecksum, TextureType);
        var original = NgcSceneFile.ParseForExport(owner.ReadEntryBytes(model), out var wii, out var coverage);
        if (!wii || !HasRigidHierarchy(original))
        {
            throw new InvalidDataException($"Unsupported Wii vehicle part hierarchy for {key:X8}.");
        }
        var materials = original.Materials.Select(material => material.Checksum).ToHashSet();
        if (materials.Count != original.Materials.Length || original.Sectors.SelectMany(sector => sector.Meshes)
            .Any(mesh => !materials.Contains(mesh.MaterialChecksum)))
        {
            throw new InvalidDataException($"Missing or ambiguous Wii vehicle material for {key:X8}.");
        }
        token.ThrowIfCancellationRequested();
        var textures = NgcSceneTextureBank.TryOpen(owner.ReadEntryBytes(bank), coverage) ??
            throw new InvalidDataException($"Could not decode original Wii vehicle texture bank {bank.PakAssetChecksum:X8}.");
        if (original.Materials.SelectMany(material => material.Passes)
            .Any(pass => pass.TextureChecksum != 0 && !textures.ContainsTexture(pass.TextureChecksum)))
        {
            throw new InvalidDataException($"Missing source texture ordinal for Wii vehicle {key:X8}.");
        }
        token.ThrowIfCancellationRequested();
        var rigid = new ConsoleScene
        {
            Materials = original.Materials,
            Sectors = original.Sectors,
            Links = original.Links,
            NgcPositionPools = original.NgcPositionPools,
            ApplyHierarchyTransforms = true
        };
        var materialStart = MeshModelParser.AppendXbxMaterials(document, rigid, prefix);
        var first = document.Nodes.Count;
        var roots = document.Scenes.Count == 0 ? 0 : document.Scenes[0].RootNodeIndices.Count;
        XbxGeometryWriter.PopulateXbxScene(document, rigid, textures.ResolveTexture,
            materialStartIndex: materialStart, namePrefix: prefix, textureNamePrefix: prefix, ngcTextures: textures);
        var parts = document.Nodes.GetRange(first, document.Nodes.Count - first);
        if (parts.Count == 0 || parts.Any(part => !part.MeshIndex.HasValue || part.ChildNodeIndices.Count != 0))
        {
            throw new InvalidDataException($"The Wii vehicle {key:X8} has no usable rigid mesh parts.");
        }
        // Each placement owns its nodes. All instances reference the same original meshes, materials and images.
        document.Nodes.RemoveRange(first, parts.Count);
        document.Scenes[0].RootNodeIndices.RemoveRange(roots, parts.Count);
        return parts;
    }

    private static bool HasRigidHierarchy(ConsoleScene scene)
    {
        if (scene.Sectors.Length == 0 || scene.Links.Length == 0)
        {
            return false;
        }
        for (var i = 0; i < scene.Links.Length; i++)
        {
            var link = scene.Links[i];
            if (link.BoneIndex != i || (i == 0 ? link.ParentIndex != -1 || link.ParentChecksum != 0 :
                    (uint)link.ParentIndex >= i || link.ParentChecksum != scene.Links[link.ParentIndex].SectorChecksum) ||
                !ModelTransformDecomposition.TryDecomposeFiniteAffine(link.Transform, out _, out _, out _))
            {
                return false;
            }
        }
        return scene.Sectors.All(sector => !sector.IsSkinned && (uint)sector.BoneIndex < scene.Links.Length &&
            scene.Links[sector.BoneIndex].SectorChecksum == sector.Checksum);
    }

    private static ArchiveEntry Member(ArchiveAssetBackend owner, uint key, uint type)
    {
        var matches = owner.Entries.Where(entry => entry.PakAssetChecksum == key).Take(2).ToArray();
        if (key != 0 && matches is [var entry] && entry.PakTypeHash == type &&
            !entry.InCompanion && !entry.IsCompressed && entry.Offset >= 0 && entry.Size > 0)
        {
            return entry;
        }
        throw new InvalidDataException($"Missing, ambiguous or invalid Wii vehicle member {key:X8} in '{owner.ArchivePath}'.");
    }
}
