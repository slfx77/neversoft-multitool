// SPDX-License-Identifier: 0BSD

using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Ddm;

/// <summary>Maps the original Xbox DDM object bank in its stored coordinates, before any level placement or writer preparation.</summary>
internal static class DdmModelDocumentMapper
{
    private static readonly SceneSourceBasis SourceBasis = new(-Vector3.UnitY, Vector3.UnitZ,
        provenance: SceneValueProvenance.Assumed,
        evidence: "DDM coordinates are stored unchanged. NMT's Y-up export uses (-X, -Y, +Z); +Z denotes the coordinate direction.");

    // geom.xvu passes vertex diffuse through; the stored material diffuse is not a multiplier.
    private static readonly SceneMaterialSource Surface = new(Vector4.One, true, SceneLightingModel.Lambert,
        requiredPreparation: new SceneMaterialPreparationRequirement("nmt.ddm.textureStages",
            "Resolve the PSX texture-stage declarations and corresponding DDX data before rendering the Xbox material."));

    internal static SharedDocument Map(DdmFile source, string name, string sourceIdentity, SceneNativeState sourceLayout,
        DdmInspectionTextures textures, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(sourceLayout);
        ArgumentNullException.ThrowIfNull(textures);
        cancellationToken.ThrowIfCancellationRequested();
        var nodes = new List<SceneNode>(source.Objects.Count);
        var meshes = new List<SceneMesh>();
        var materials = new List<SceneMaterial>();
        var images = new List<SceneImage>();
        var imageIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var obj in source.Objects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var firstMaterial = materials.Count;
            foreach (var material in obj.Materials)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int? image = null;
                if (DdmInspectionTextures.IsNamedReference(material.TextureName))
                {
                    if (!imageIndices.TryGetValue(material.TextureName, out var index))
                    {
                        index = images.Count;
                        images.Add(textures.ForReference(material.TextureName));
                        imageIndices.Add(material.TextureName, index);
                    }
                    image = index;
                }
                materials.Add(MapMaterial(material, image));
            }

            var primitives = new List<ScenePrimitive>();
            for (var split = 0; split < obj.Splits.Count; split++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var primitive = MapSplit(obj, split, firstMaterial, primitives.Count == 0, cancellationToken);
                if (primitive is not null) primitives.Add(primitive);
            }
            int? mesh = null;
            if (primitives.Count != 0)
            {
                mesh = meshes.Count;
                meshes.Add(new SceneMesh(obj.Name, primitives));
            }
            nodes.Add(new SceneNode(obj.Name, Matrix4x4.Identity, meshIndex: mesh,
                extrasJson: DdmSourceMetadata.Object(obj, cancellationToken)));
        }

        var diagnostics = new List<SceneDiagnostic>
        {
            new("nmt.ddm.objectBank", DocumentText.Raw("Object-local geometry; PSX level placements are separate."),
                SceneDiagnosticSeverity.Information)
        };
        if (materials.Count != 0)
            diagnostics.Add(new SceneDiagnostic("nmt.ddm.textureStages", DocumentText.Raw(Surface.RequiredPreparation!.Reason)));
        var document = new SharedDocument("DDM", name, [new SceneDefinition(name, Enumerable.Range(0, nodes.Count))],
            nodes, meshes, materials, images, sourceIdentity: sourceIdentity, units: SceneUnits.Unknown, sourceBasis: SourceBasis,
            nativeStates: [sourceLayout], diagnostics: diagnostics);
        SceneValidation.ValidateStructure(document, cancellationToken);
        return document;
    }

    private static SceneMaterial MapMaterial(DdmMaterial source, int? image)
    {
        var alpha = DdmSourceMaterialState.Resolve(source.Flags, null, null);
        SceneBlendState? blend = null;
        if (alpha == DdmSourceAlphaMode.Additive)
        {
            var equation = new SceneBlendEquation(new SceneBlendTerm(Vector4.Zero, Vector4.One, SceneBlendInput.SourceAlpha),
                SceneBlendTerm.One);
            blend = new SceneBlendState(equation, equation, true);
        }
        var state = new SceneRenderState(blend: blend, cull: (source.Flags & 2) != 0 ? SceneCullMode.None : SceneCullMode.Back,
            frontFace: SceneFaceWinding.Clockwise);
        return SceneMaterialSummary.Derive(source.Name, Surface, state, DdmSourceMetadata.Material(source, image)).Material;
    }

    private static ScenePrimitive? MapSplit(DdmObject obj, int ordinal, int firstMaterial, bool keepVertexPool,
        CancellationToken token)
    {
        var split = obj.Splits[ordinal];
        var end = (int)split.IndexOffset + split.IndexCount;
        if (end > obj.Indices.Length || split.MaterialIndex >= obj.Materials.Count)
            throw new InvalidDataException($"DDM object '{obj.Name}', split {ordinal} has an invalid index range or material.");
        var triangles = new List<int>();
        for (var i = (int)split.IndexOffset; i < end; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var c = obj.Indices[i];
            if (c >= obj.Vertices.Count)
                throw new InvalidDataException($"DDM object '{obj.Name}', split {ordinal} references absent vertex {c}.");
            var step = i - split.IndexOffset;
            if (step < 2) continue;
            var a = obj.Indices[i - 2];
            var b = obj.Indices[i - 1];
            if (a == b || b == c || a == c) continue;
            if ((step & 1) != 0) (a, b) = (b, a);
            triangles.Add(a);
            triangles.Add(b);
            triangles.Add(c);
        }
        if (triangles.Count == 0) return null;

        // Keep the full authored pool once, including unreferenced or coincident rows. A split's material
        // needs its own primitive in ModelDocument, but later splits only need their own referenced rows.
        var vertices = new List<SceneVertex>(keepVertexPool ? obj.Vertices.Count : Math.Min(obj.Vertices.Count, split.IndexCount));
        if (keepVertexPool)
        {
            for (var i = 0; i < obj.Vertices.Count; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                vertices.Add(Vertex(obj.Vertices[i]));
            }
        }
        else
        {
            var localIndex = new Dictionary<int, int>();
            for (var i = 0; i < triangles.Count; i++)
            {
                if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
                var vertex = triangles[i];
                if (!localIndex.TryGetValue(vertex, out var local))
                {
                    local = vertices.Count;
                    localIndex.Add(vertex, local);
                    vertices.Add(Vertex(obj.Vertices[vertex]));
                }
                triangles[i] = local;
            }
        }
        return new ScenePrimitive(FormattableString.Invariant($"split_{ordinal:D3}"), vertices, triangles,
            checked(firstMaterial + split.MaterialIndex), SceneColorEncoding.UnsignedByteNormalized);
    }

    private static SceneVertex Vertex(DdmVertex vertex) => new(new Vector3(vertex.X, vertex.Y, vertex.Z),
        new Vector3(vertex.NX, vertex.NY, vertex.NZ), new Vector4(vertex.R, vertex.G, vertex.B, vertex.A) / 255f,
        new Vector2(vertex.U, vertex.V));
}
