// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Qb;
using ConsoleScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>Places rigid Wii course objects at the game's literal startup pose.</summary>
internal static class DhjWiiStartupPlacement
{
    internal static Matrix4x4 ReadTransform(DhjWiiZoneNode node, string zone)
    {
        if (node.Pos is not { } position)
        {
            throw new InvalidDataException($"Wii zone '{zone}' object {node.Name:X8} has no literal position.");
        }
        if (node.Scale is { } scale && scale.Scalar != 1f && scale.Vector != Vector3.One)
        {
            throw new InvalidDataException($"Wii zone '{zone}' object {node.Name:X8} has an unqualified scale.");
        }

        // The original initializer at 800AC5F4 applies authored radians in X, Y, Z order.
        var angles = node.Angles ?? Vector3.Zero;
        return Matrix4x4.CreateRotationX(angles.X) * Matrix4x4.CreateRotationY(angles.Y)
            * Matrix4x4.CreateRotationZ(angles.Z) * Matrix4x4.CreateTranslation(position);
    }

    internal static ConsoleScene SelectEmbeddedObjects(ConsoleScene source,
        IReadOnlyDictionary<uint, DhjWiiZoneNode> levelObjects, string zone, bool includeLevelObjects)
    {
        var sectors = new List<XbxSector>(source.Sectors.Length);
        foreach (var sector in source.Sectors)
        {
            if (!levelObjects.TryGetValue(sector.Checksum, out var node))
            {
                sectors.Add(sector);
                continue;
            }

            // The original scene disables every source LevelObject sector before its script can clone it.
            if (includeLevelObjects && node.CreatedAtStart == true)
            {
                sectors.Add(PlaceSector(sector, ReadTransform(node, zone)));
            }
        }
        return new ConsoleScene
        {
            Materials = source.Materials,
            Sectors = sectors.ToArray(),
            Links = source.Links,
            NgcPositionPools = source.NgcPositionPools,
            ApplyHierarchyTransforms = source.ApplyHierarchyTransforms,
            NativeSkinProfile = source.NativeSkinProfile
        };
    }

    /// <summary>The direct Blender importer places each mesh with an absolute world matrix.</summary>
    internal static Matrix4x4[] ResolveWorldTransforms(ModelDocument document, CancellationToken token)
    {
        var transforms = new Matrix4x4[document.Nodes.Count];
        var seen = new HashSet<int>();
        var pending = new Stack<(int Index, Matrix4x4 Parent)>();
        foreach (var root in document.Scenes.Single().RootNodeIndices)
        {
            pending.Push((root, Matrix4x4.Identity));
        }
        while (pending.TryPop(out var item))
        {
            token.ThrowIfCancellationRequested();
            if ((uint)item.Index >= (uint)transforms.Length || !seen.Add(item.Index))
            {
                throw new InvalidDataException("The Wii course contains an invalid or multiply parented model node.");
            }
            var node = document.Nodes[item.Index];
            var world = node.Transform * item.Parent;
            transforms[item.Index] = world;
            foreach (var child in node.ChildNodeIndices)
            {
                pending.Push((child, world));
            }
        }
        if (seen.Count != transforms.Length)
        {
            throw new InvalidDataException("The Wii course contains a model node outside its scene.");
        }
        return transforms;
    }

    private static XbxSector PlaceSector(XbxSector sector, Matrix4x4 transform) => new()
    {
        Checksum = sector.Checksum,
        BoneIndex = sector.BoneIndex,
        Name = sector.Name,
        RigidTransform = (sector.RigidTransform ?? Matrix4x4.Identity) * transform,
        Flags = sector.Flags,
        BboxMin = sector.BboxMin,
        BboxMax = sector.BboxMax,
        BsphereCenter = sector.BsphereCenter,
        BsphereRadius = sector.BsphereRadius,
        SourceVertexCount = sector.SourceVertexCount,
        SourceVertexStride = sector.SourceVertexStride,
        SourceUvSetCount = sector.SourceUvSetCount,
        Meshes = sector.Meshes
    };
}
