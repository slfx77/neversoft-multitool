// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

internal static class HavokCollisionModel
{
    internal static ModelDocument Read(MeshImportRequest request)
    {
        var token = request.CancellationToken;
        var surfaces = HavokCollisionFile.Read(request.Source, token);
        var document = new ModelDocument { Name = request.OutputStem, SourceKind = ModelSourceKind.Collision };
        document.NativeMetadata.Add(new CollisionRenderMetadata(surfaces.Length));
        document.Materials.Add(new RenderMaterial
        {
            Name = "collision",
            BaseColor = new Vector4(0.7f, 0.7f, 0.7f, 1f),
            DoubleSided = true,
            Unlit = true
        });
        for (var i = 0; i < surfaces.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var surface = surfaces[i];
            var name = FormattableString.Invariant($"collision_{i}");
            var mesh = new ModelMesh { Name = name };
            if (surface.Cylinder is { } cylinder)
            {
                mesh.NativeMetadata.Add(new HavokCylinderMetadata(cylinder));
            }
            else if (surface.Sphere is { } sphere)
            {
                mesh.NativeMetadata.Add(new HavokSphereMetadata(sphere));
            }
            else if (surface.Capsule is { } capsule)
            {
                mesh.NativeMetadata.Add(new HavokCapsuleMetadata(capsule));
            }
            var vertices = new List<ModelVertex>(surface.Vertices.Length);
            foreach (var position in surface.Vertices)
            {
                token.ThrowIfCancellationRequested();
                vertices.Add(new ModelVertex(position, Vector3.UnitY, Vector4.One, Vector2.Zero));
            }
            ModelDocumentGeometryAdapter.AddPrimitive(mesh, name, 0, vertices, surface.Indices.ToList());
            ModelDocumentGeometryAdapter.AddMeshNode(document, name, mesh);
        }
        ModelDocumentGeometryAdapter.FinalizeTriangleCount(document);
        return document;
    }
}

internal sealed record HavokCylinderMetadata(HavokCollisionCylinder Shape)
    : NativeRenderMetadata("havokCylinder");

internal sealed record HavokSphereMetadata(HavokCollisionSphere Shape)
    : NativeRenderMetadata("havokSphere");

internal sealed record HavokCapsuleMetadata(HavokCollisionCapsule Shape)
    : NativeRenderMetadata("havokCapsule");
