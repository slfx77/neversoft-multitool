// SPDX-License-Identifier: 0BSD

using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>One visible or dimmed collision class, in the level's displayed coordinates.</summary>
internal sealed record PsxCollisionLines(PsxCollisionFlagsRenderMetadata Flags, Vector3 Color, Vector3[] Vertices);

/// <summary>Adapts the existing PS1 collision surface to independent line pairs for native inspection.</summary>
internal static class PsxCollisionWireframe
{
    // The compatibility viewer dims collision-only faces in linear space by this amount.
    private const float InvisibleFaceColorScale = 0.2f;

    internal static IReadOnlyList<PsxCollisionLines> Build(ModelDocument renderDocument, AssetSource source,
        string sceneFileName, CancellationToken token)
    {
        if (renderDocument.NativeSource is not PsxNativeSource native)
        {
            return [];
        }

        // The resolved collision surface is independent of camera framing, export and packet admission.
        var collision = ModelDocument.CreateNative(renderDocument.Name, ModelSourceKind.Psx, native);
        if (!CollisionOverlayResolver.TryPopulate(collision, source, sceneFileName, ModelSourceKind.Psx,
                cancellationToken: token))
        {
            return [];
        }

        var batches = new List<PsxCollisionLines>();
        foreach (var primitive in collision.Meshes.SelectMany(static mesh => mesh.Primitives))
        {
            token.ThrowIfCancellationRequested();
            var flags = primitive.NativeMetadata.OfType<PsxCollisionFlagsRenderMetadata>().Single();
            var rgb = PsxCollisionClassifier.Colour(flags.Class);
            var display = new Vector4(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1f);
            var linear = PsxGeometryHelpers.DisplayRgbToLinear(display);
            var color = new Vector3(linear.X, linear.Y, linear.Z);
            if (flags.LoaderInvisible)
            {
                color *= InvisibleFaceColorScale;
            }

            var lines = new Vector3[checked(2 * primitive.Indices.Length)];
            for (var index = 0; index < primitive.Indices.Length; index += 3)
            {
                token.ThrowIfCancellationRequested();
                var a = primitive.Vertices[primitive.Indices[index]].Position;
                var b = primitive.Vertices[primitive.Indices[index + 1]].Position;
                var c = primitive.Vertices[primitive.Indices[index + 2]].Position;
                var output = 2 * index;
                lines[output] = a;
                lines[output + 1] = b;
                lines[output + 2] = b;
                lines[output + 3] = c;
                lines[output + 4] = c;
                lines[output + 5] = a;
            }

            batches.Add(new PsxCollisionLines(flags, color, lines));
        }

        return batches;
    }
}
