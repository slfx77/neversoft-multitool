// SPDX-License-Identifier: 0BSD
using System.Globalization;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     The part of a parsed PS1 level the native view draws (level track L6): the level's document, with every node the
///     view leaves out turned into a mesh-less placeholder that keeps its index, and the names of what it leaves out.
/// </summary>
/// <remarks>
///     Left out today: uninstantiated N-Gage model bank entries and a co-located distant backdrop no background registration names
///     (<see cref="PsxSkyRenderMetadata.Unregistered" />). Named but drawn: a layer set whose start node is not proven
///     (<see cref="PsxSkyRenderMetadata.StartNodeNotProven" />). The exports keep both. The placeholder's mesh stays in
///     the document, unreferenced, so mesh and primitive indices keep their meaning.
/// </remarks>
/// <param name="Document">The document the native adapter takes: the level itself when nothing is left out.</param>
/// <param name="NotDrawn">What the native view leaves out or draws with a doubt, by name, in node order.</param>
internal sealed record PsxNativeSceneSubset(ModelDocument Document, IReadOnlyList<string> NotDrawn)
{
    /// <summary>Selects what the native view draws of a parsed level.</summary>
    /// <param name="level">The parsed level, unchanged.</param>
    /// <param name="token">Cancels the traversal.</param>
    /// <returns>The subset; its document is <paramref name="level" /> itself when no node is left out.</returns>
    internal static PsxNativeSceneSubset Create(ModelDocument level, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(level);
        var native = level.NativeSource as PsxNativeSource;
        var membership = native?.NodeMembership;
        var omitted = new HashSet<int>();
        var notDrawn = new List<string>();
        var startNodeDoubt = false;
        for (var index = 0; index < level.Nodes.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            if (level.Nodes[index].MeshIndex is not { } mesh || (uint)mesh >= (uint)level.Meshes.Count)
            {
                continue;
            }
            var range = membership?.Find(index);
            if (native is { IsNgageOrdering: true } &&
                range is { Pass: PsxNodePass.ObjectBank, Kind: PsxNodeRangeKind.Object, TriggerNodeIndex: null,
                    FileName: { } resource, ObjectIndex: { } bankObject } &&
                native.NgageResourceOnlyRegions.Contains(resource))
            {
                omitted.Add(index);
                notDrawn.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{resource} object {bankObject} (model bank resource; no authored placement)"));
                continue;
            }
            var sky = level.Meshes[mesh].Primitives.SelectMany(static primitive => primitive.NativeMetadata)
                .OfType<PsxSkyRenderMetadata>().ToArray();
            startNodeDoubt |= sky.Any(static layer => layer.StartNodeNotProven);
            if (!sky.Any(static layer => layer.Unregistered))
            {
                continue;
            }
            omitted.Add(index);
            var name = range is { FileName: { } file, ObjectIndex: { } objectIndex }
                ? string.Create(CultureInfo.InvariantCulture, $"{file} object {objectIndex}")
                : level.Nodes[index].Name;
            notDrawn.Add(name + " (a distant backdrop no background registration names; how the game draws it was not read)");
        }
        if (startNodeDoubt)
        {
            notDrawn.Add("Sky layers: the level's start node is not proven, so the first registering node's set is drawn");
        }
        return new PsxNativeSceneSubset(omitted.Count == 0 ? level : WithPlaceholders(level, omitted), notDrawn);
    }

    /// <summary>Copies the level with the given nodes turned into mesh-less placeholders.</summary>
    /// <param name="level">The parsed level, unchanged.</param>
    /// <param name="omitted">The nodes left out.</param>
    /// <returns>A document sharing every other element with the level.</returns>
    private static ModelDocument WithPlaceholders(ModelDocument level, HashSet<int> omitted)
    {
        var copy = new ModelDocument
        {
            Name = level.Name,
            PreserveVertexNormals = level.PreserveVertexNormals,
            SourceKind = level.SourceKind,
            NativeSource = level.NativeSource,
            TriangleCount = level.TriangleCount
        };
        copy.Scenes.AddRange(level.Scenes);
        copy.Meshes.AddRange(level.Meshes);
        copy.Skeletons.AddRange(level.Skeletons);
        copy.PerspectiveCameras.AddRange(level.PerspectiveCameras);
        copy.Animations.AddRange(level.Animations);
        copy.Materials.AddRange(level.Materials);
        copy.Textures.AddRange(level.Textures);
        copy.NativeMetadata.AddRange(level.NativeMetadata);
        copy.VisibilityGroups.AddRange(level.VisibilityGroups);
        for (var index = 0; index < level.Nodes.Count; index++)
        {
            var node = level.Nodes[index];
            if (!omitted.Contains(index))
            {
                copy.Nodes.Add(node);
                continue;
            }
            var placeholder = new ModelNode { Name = node.Name, Transform = node.Transform };
            placeholder.ChildNodeIndices.AddRange(node.ChildNodeIndices);
            placeholder.NativeMetadata.AddRange(node.NativeMetadata);
            copy.Nodes.Add(placeholder);
        }
        return copy;
    }
}
