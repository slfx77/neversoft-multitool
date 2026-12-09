// SPDX-License-Identifier: 0BSD
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Slfx77.Multitool.Core.Models;
using SharedModelDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A PS1 level's background in a packet scene: the framebuffer clear and the camera-locked sky layers, as the engine
///     draws them (staging-k7k9 1c, all six builds).
/// </summary>
/// <remarks>
///     <para>
///         The clear is the TRG's <c>SetSkyColor</c> (<see cref="PsxSkyBackdropMetadata" />): the engine clears the
///         framebuffer to it every frame. The scene carries it as the extras value <c>psxBackdrop</c>, read back by
///         <see cref="Backdrop" />.
///     </para>
///     <para>
///         A sky layer (<see cref="PsxSkyRenderMetadata" />) is drawn with its origin at the eye and its model axes on the
///         world axes: the node keeps no translation and becomes a sky node, which Shared draws before every world
///         primitive, centred on the camera. Its node order is the layers' paint order (the writer emits them by rank).
///         The packet route draws sky nodes without depth test or depth write. Still left to the P2 route: the faces of
///         one layer from the last to the first, and no far clip.
///     </para>
/// </remarks>
internal static class PsxSceneSky
{
    /// <summary>The scene extras key of the framebuffer clear, packed <c>R&lt;&lt;16 | G&lt;&lt;8 | B</c>.</summary>
    internal const string BackdropKey = "psxBackdrop";

    /// <summary>Refuses a background the packet scene cannot carry as the engine draws it.</summary>
    /// <param name="document">The emitted level document.</param>
    /// <param name="token">Cancels the traversal.</param>
    /// <returns>A reason, or null when the clear and every sky layer can be carried.</returns>
    internal static string? SourceReason(ModelDocument document, CancellationToken token)
    {
        var clears = document.NativeMetadata.OfType<PsxSkyBackdropMetadata>().ToArray();
        if (clears.Length > 1 || clears.Any(static clear => clear.SkyColor > 0xFFFFFF))
        {
            return "The PS1 framebuffer clear is ambiguous or outside RGB24.";
        }
        var children = new HashSet<int>(document.Nodes.SelectMany(static node => node.ChildNodeIndices));
        for (var index = 0; index < document.Nodes.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var node = document.Nodes[index];
            if (node.MeshIndex is not { } mesh || (uint)mesh >= (uint)document.Meshes.Count)
            {
                continue;
            }
            var primitives = document.Meshes[mesh].Primitives;
            var tagged = primitives.Count(static primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any());
            if (tagged == 0)
            {
                continue;
            }
            if (tagged != primitives.Count)
            {
                return "A PS1 sky mesh mixes background and world primitives.";
            }
            if (children.Contains(index) || node.ChildNodeIndices.Count != 0)
            {
                return "A PS1 sky layer must be a root placement without children.";
            }
        }
        return null;
    }

    /// <summary>Whether every primitive of a mesh belongs to a sky layer.</summary>
    /// <param name="mesh">The emitted mesh.</param>
    /// <returns>True for a nonempty sky mesh.</returns>
    internal static bool IsSkyMesh(ModelMesh mesh) =>
        mesh.Primitives.Count != 0 &&
        mesh.Primitives.All(static primitive => primitive.NativeMetadata.OfType<PsxSkyRenderMetadata>().Any());

    /// <summary>Turns each copied sky placement into a sky node with its origin at the eye.</summary>
    /// <param name="nodes">The copied nodes, in source order; changed in place.</param>
    /// <param name="document">The source document the nodes were copied from.</param>
    internal static void Present(SceneNode[] nodes, ModelDocument document)
    {
        for (var index = 0; index < document.Nodes.Count; index++)
        {
            if (document.Nodes[index].MeshIndex is not { } mesh || !IsSkyMesh(document.Meshes[mesh]))
            {
                continue;
            }
            var node = nodes[index];
            var transform = node.LocalTransform;
            transform.Translation = Vector3.Zero;
            nodes[index] = new SceneNode(node.Name, transform, node.Children, node.MeshIndex, node.ExtrasJson,
                node.SkinIndex, new SceneNodePresentation(isSky: true));
        }
    }

    /// <summary>
    ///     Gives a sky layer's semi-transparent groups their background copies: the sky blends in its own order before
    ///     the world, and Shared admits no farthest-first order on a sky node.
    /// </summary>
    /// <param name="materials">The copied surfaces; background copies are appended.</param>
    /// <param name="meshes">The copied meshes, in source order; sky meshes are rebound in place.</param>
    /// <param name="document">The source document the meshes were copied from.</param>
    internal static void BindBackgroundMaterials(List<SceneMaterial> materials, SceneMesh[] meshes, ModelDocument document)
    {
        var copies = new Dictionary<int, int>();
        for (var index = 0; index < meshes.Length; index++)
        {
            if (!IsSkyMesh(document.Meshes[index]))
            {
                continue;
            }
            var mesh = meshes[index];
            var primitives = mesh.Primitives.ToArray();
            var rebound = false;
            for (var primitive = 0; primitive < primitives.Length; primitive++)
            {
                if (primitives[primitive].MaterialIndex is not { } material ||
                    materials[material].RenderState?.DrawOrder is null || !PsxPacketBlend.IsDeclared(materials[material]))
                {
                    continue;
                }
                if (!copies.TryGetValue(material, out var copy))
                {
                    copy = materials.Count;
                    materials.Add(PsxPacketBlend.CreateBackgroundMaterial(materials[material]));
                    copies.Add(material, copy);
                }
                primitives[primitive] = primitives[primitive].WithMaterialIndex(copy);
                rebound = true;
            }
            if (rebound)
            {
                meshes[index] = new SceneMesh(mesh.Name, primitives, mesh.ExtrasJson, mesh.MorphWeights);
            }
        }
    }

    /// <summary>Refuses a background copy of a semi-transparent group drawn outside a sky node.</summary>
    /// <param name="scene">The packet scene under validation.</param>
    /// <exception cref="InvalidDataException">A world node draws a background copy.</exception>
    internal static void ValidateBackgroundMaterials(SharedModelDocument scene)
    {
        foreach (var node in scene.Nodes)
        {
            if (node.MeshIndex is not { } mesh || IsSkyNode(node))
            {
                continue;
            }
            if (scene.Meshes[mesh].Primitives.Any(primitive => primitive.MaterialIndex is { } material &&
                    PsxPacketBlend.IsBackgroundDeclared(scene.Materials[material])))
            {
                throw new InvalidDataException("A PS1 sky surface's blend is drawn outside its sky layer.");
            }
        }
    }

    /// <summary>Records the framebuffer clear in the scene extras.</summary>
    /// <param name="extras">The scene's extras object.</param>
    /// <param name="document">The source document.</param>
    internal static void AddExtras(JsonObject extras, ModelDocument document)
    {
        if (document.NativeMetadata.OfType<PsxSkyBackdropMetadata>().FirstOrDefault() is { } clear)
        {
            extras[BackdropKey] = clear.SkyColor;
        }
    }

    /// <summary>Whether a node of a packet scene is a sky node the packet route draws.</summary>
    /// <param name="node">The scene node.</param>
    /// <returns>True for a childless sky node with no other presentation.</returns>
    internal static bool IsSkyNode(SceneNode node) =>
        node.Presentation is { IsSky: true, Billboard: SceneBillboardMode.None, Flipbook: null } &&
        node.Children.Count == 0;

    /// <summary>Marks the nodes the packet route draws as background, without depth.</summary>
    /// <param name="scene">The admitted packet scene.</param>
    /// <returns>One flag per node.</returns>
    internal static bool[] SkyNodes(SharedModelDocument scene) =>
        scene.Nodes.Select(static node => node.Presentation?.IsSky == true).ToArray();

    /// <summary>Reads the scene's framebuffer clear as linear RGB, the form a view's background takes.</summary>
    /// <param name="scene">An admitted packet scene.</param>
    /// <returns>The clear, or null when the level names none.</returns>
    internal static Vector3? Backdrop(SharedModelDocument scene)
    {
        if (scene.ExtrasJson is null)
        {
            return null;
        }
        using var extras = JsonDocument.Parse(scene.ExtrasJson);
        if (!extras.RootElement.TryGetProperty(BackdropKey, out var value) || !value.TryGetUInt32(out var rgb) ||
            rgb > 0xFFFFFF)
        {
            return null;
        }
        return new Vector3(Linear((rgb >> 16) & 255), Linear((rgb >> 8) & 255), Linear(rgb & 255));
    }

    /// <summary>Converts one display channel to linear light.</summary>
    /// <param name="channel">The 8-bit display value.</param>
    /// <returns>The linear value.</returns>
    private static float Linear(uint channel)
    {
        var value = channel / 255f;
        return value <= 0.04045f ? value / 12.92f : MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
    }
}
