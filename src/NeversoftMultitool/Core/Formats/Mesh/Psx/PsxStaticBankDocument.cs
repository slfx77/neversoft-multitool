// SPDX-License-Identifier: 0BSD
using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Models;
using SharedDocument = Slfx77.Multitool.Core.Models.ModelDocument;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>Projects the original PS1 draw packets and object placements without a renderer or export-model round trip.</summary>
internal static class PsxStaticBankDocument
{
    internal static SharedDocument Map(PsxMeshFile file, PsxStaticBankLayout layout, byte[] bytes,
        AssetReference reference, bool full, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var identity = reference.ToString();
        var name = Path.GetFileNameWithoutExtension(reference.Path);
        var rig = layout.Character is { } actor ? new PsxCharacterBankDocument(file, actor, bytes, reference, token) : null;
        var resources = new PsxIndexedBankMaterials(layout.Textures, Palette(file, layout, bytes, reference),
            bytes, reference, full, token, character: rig != null);
        var meshes = new SceneMesh[file.Meshes.Count];
        for (var i = 0; i < meshes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var mesh = file.Meshes[i];
            var hash = file.MeshNameHashes[i];
            var label = FormattableString.Invariant($"mesh_{hash:X8}");
            var meta = FormattableString.Invariant(
                $$"""{"ordinal":{{i}},"offset":{{layout.MeshOffsets[i]}},"nameHash":{{hash}},"flags":{{mesh.Flags}},"normalCount":{{mesh.Normals.Count}},"lodDepth":{{mesh.LodDepth}},"lodNextMeshIndex":{{mesh.LodNextMeshIndex}}}""");
            meshes[i] = new SceneMesh(label, Geometry(file, i, layout.MeshOffsets[i], bytes, resources, rig != null, token), meta);
        }
        var nodes = rig?.Nodes ?? Placements(file, token);
        var header = FormattableString.Invariant(
            $$"""{"version":{{file.Version}},"objectCount":{{file.Objects.Count}},"meshCount":{{meshes.Length}},"vertexDivisor":{{file.ScaleDivisor}},"translationDivisor":{{file.TranslationDivisor}},"byteLength":{{bytes.Length}}}""");
        ReadOnlyMemory<byte>? raw = full ? new ReadOnlyMemory<byte>(bytes) : (ReadOnlyMemory<byte>?)null;
        var state = new SceneNativeState(new SceneElementRef(SceneElementKind.Document), "nmt.psx.file", 1, header,
            new SceneSourceLocation(identity, "layout", 0, bytes.Length, reference), raw);
        var description = DocumentText.Raw("These are original PS1 object placements and packet colors. Render flags and collision words are retained on the authored faces.");
        var document = new SharedDocument("PSX", name, [new SceneDefinition(name, rig?.Roots ?? Enumerable.Range(0, nodes.Length))],
            nodes, meshes, resources.Materials, resources.Images, resources.Samplers,
            sourceIdentity: identity, units: SceneUnits.Unknown, sourceBasis: SceneSourceBasis.Unknown,
            palettes: resources.Palettes, nativeStates: rig == null ? [state] : [state, rig.AnimationBank],
            skins: rig == null ? [] : [rig.Skin],
            diagnostics: [new SceneDiagnostic("nmt.psx.packetState", description, SceneDiagnosticSeverity.Information)]);
        SceneValidation.ValidateStructure(document, token);
        return document;
    }

    private static SceneNode[] Placements(PsxMeshFile file, CancellationToken token)
    {
        var nodes = new SceneNode[file.Objects.Count];
        for (var i = 0; i < nodes.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var obj = file.Objects[i];
            var offset = PsxMeshSemantics.GetObjectOffset(file, obj);
            var meta = FormattableString.Invariant(
                $$"""{"ordinal":{{i}},"flags":{{obj.Flags}},"rawPosition":[{{obj.RawX}},{{obj.RawY}},{{obj.RawZ}}],"meshIndex":{{obj.MeshIndex}}}""");
            nodes[i] = new SceneNode($"object_{i}", Matrix4x4.CreateTranslation(offset), meshIndex: obj.MeshIndex, extrasJson: meta);
        }
        return nodes;
    }

    private static ScenePalette[] Palette(PsxMeshFile file, PsxStaticBankLayout layout, byte[] bytes, AssetReference reference)
    {
        if (file.GouraudPalette is not { } palette) return [];
        var entries = new ScenePaletteEntry[palette.Length];
        var data = bytes.AsMemory(layout.PaletteOffset, 4 * entries.Length);
        for (var i = 0; i < entries.Length; i++)
        {
            var rgb = data.Span[(i * 4)..];
            entries[i] = new ScenePaletteEntry(rgb[0], rgb[1], rgb[2], 255);
        }
        var location = new SceneSourceLocation(reference.ToString(), "RGBs", layout.PaletteOffset, data.Length, reference);
        return [new ScenePalette("RGBs", ScenePaletteEncoding.Rgb8, "PSX", data, entries,
            new ScenePaletteRule("nmt.psx.rgbs", SceneValueProvenance.ReverseEngineered,
                "The GPU uses the three stored color bytes. The fourth byte is padding; entries are opaque."), location)];
    }

    private static IEnumerable<ScenePrimitive> Geometry(PsxMeshFile file, int meshIndex, int sourceOffset, byte[] bytes,
        PsxIndexedBankMaterials resources, bool character, CancellationToken token)
    {
        var mesh = file.Meshes[meshIndex];
        var faces = mesh.Faces;
        var usedPoints = new bool[mesh.Vertices.Count];
        var materials = new int?[faces.Count];
        for (var i = 0; i < faces.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var face = faces[i];
            usedPoints[face.Index0] = usedPoints[face.Index1] = usedPoints[face.Index2] = true;
            if (face.IsQuad) usedPoints[face.Index3] = true;
            materials[i] = resources.Material(face);
        }
        for (var first = 0; first < faces.Count;)
        {
            var end = first + 1;
            var material = materials[first];
            while (end < materials.Length && materials[end] == material) end++;
            var binding = material is { } m ? resources.Materials[m].Texture : null;
            var image = binding is { } texture ? resources.Images[texture.ImageIndex].Source!.Descriptor : null;
            yield return MapRun(file, meshIndex, bytes, first, end - first, material, image,
                first == 0 ? usedPoints : null, sourceOffset, character, token);
            first = end;
        }
    }

    private static ScenePrimitive MapRun(PsxMeshFile file, int meshIndex, byte[] bytes, int start, int count,
        int? material, SceneTextureDescriptor? image, bool[]? usedPoints, int sourceOffset, bool character, CancellationToken token)
    {
        var mesh = file.Meshes[meshIndex];
        var vertices = new List<SceneVertex>(count * 4);
        List<int>? joints = character ? new(count * 4) : null;
        var sourcePoints = new List<int>(count * 4);
        var sizes = new int[count];
        var corners = new List<int>(count * 4);
        var triangles = new List<int>(count * 6);
        var packetPoints = new byte[count * 4];
        var packetColors = new byte[count * 4];
        var packetWords = new byte[count * 6];
        var textureSlots = image is null ? [] : new byte[count * 4];
        var packetUv = image is null ? [] : new byte[count * 8];
        var extension = character ? new byte[count * 12] : null;
        var extensionSizes = character ? new byte[count] : null;
        for (var f = 0; f < count; f++)
        {
            token.ThrowIfCancellationRequested();
            var face = mesh.Faces[start + f];
            var info = mesh.FaceReadInfos[start + f];
            var native = bytes.AsSpan(checked((int)info.Offset), info.Length);
            native[4..8].CopyTo(packetPoints.AsSpan(f * 4));
            native[8..12].CopyTo(packetColors.AsSpan(f * 4));
            native[..2].CopyTo(packetWords.AsSpan(f * 6));
            native[12..16].CopyTo(packetWords.AsSpan(f * 6 + 2));
            if (image is not null)
            {
                native[16..20].CopyTo(textureSlots.AsSpan(f * 4));
                native[20..28].CopyTo(packetUv.AsSpan(f * 8));
                if (extension != null)
                {
                    var tail = native[28..];
                    tail.CopyTo(extension.AsSpan(f * 12));
                    extensionSizes![f] = (byte)tail.Length;
                }
            }
            var first = vertices.Count;
            var color = PsxGeometryHelpers.ComputePsxFaceColors(file.Version, face, file.GouraudPalette);
            AddCorner(0, face.Index0, color.C0);
            AddCorner(1, face.Index1, color.C1);
            AddCorner(2, face.Index2, color.C2);
            triangles.Add(first);
            triangles.Add(first + 1);
            triangles.Add(first + 2);
            corners.Add(first);
            corners.Add(first + 1);
            if (face.IsQuad)
            {
                // PS1 quads are two clockwise triangles sharing the second and third packet slots.
                AddCorner(3, face.Index3, color.C3);
                triangles.Add(first + 1);
                triangles.Add(first + 3);
                triangles.Add(first + 2);
                corners.Add(first + 3);
            }
            corners.Add(first + 2);
            sizes[f] = face.IsQuad ? 4 : 3;

            void AddCorner(int slot, uint sourcePoint, Vector4 rgba)
            {
                var point = (int)sourcePoint;
                var position = PositionAndJoint(point, out var resolved);
                var normalMesh = mesh;
                var normalPoint = point;
                if (resolved is { UsedAttachment: true } && file.Meshes[resolved.SourceMeshIndex].HasPerVertexNormals)
                {
                    normalMesh = file.Meshes[resolved.SourceMeshIndex];
                    normalPoint = resolved.SourceVertexIndex;
                }
                var n = normalMesh.Normals[normalMesh.HasPerVertexNormals ? normalPoint : (int)face.NormalIndex];
                var nativeUv = face.GetTextureCoordinate(slot);
                var uv = image is null ? Vector2.Zero : PsxGeometryHelpers.ComputePsxTextureUv(file.Version, face,
                    nativeUv.U, nativeUv.V, image.Width!.Value, image.Height!.Value);
                vertices.Add(new SceneVertex(position, new Vector3(n.X, n.Y, n.Z), rgba, uv));
                sourcePoints.Add(point);
            }
        }
        var attributes = new List<SceneAttributeStream>();
        // Every run addresses the same mesh point bank. Carry its raw data and its unused points only once.
        if (usedPoints is not null)
        {
            for (var p = 0; p < usedPoints.Length; p++)
            {
                token.ThrowIfCancellationRequested();
                if (usedPoints[p]) continue;
                vertices.Add(new SceneVertex(PositionAndJoint(p, out _), Vector3.Zero, Vector4.One, Vector2.Zero));
                sourcePoints.Add(p);
            }
            attributes.Add(new SceneAttributeStream("Stored XYZ and type", "nmt.psx.point", SceneAttributeDomain.Point,
                SceneAttributeComponentType.Int16, 4, mesh.Vertices.Count, bytes.AsSpan(sourceOffset + 28, 8 * mesh.Vertices.Count)));
        }
        attributes.Add(new SceneAttributeStream("Packet vertex slots", "nmt.psx.packetPoints", SceneAttributeDomain.Face,
            SceneAttributeComponentType.UInt8, 4, count, packetPoints));
        attributes.Add(new SceneAttributeStream("Packet RGB and mode", "nmt.psx.packetColor", SceneAttributeDomain.Face,
            SceneAttributeComponentType.UInt8, 4, count, packetColors));
        attributes.Add(new SceneAttributeStream("Draw flags, normal index and collision flags", "nmt.psx.packetWords", SceneAttributeDomain.Face,
            SceneAttributeComponentType.UInt16, 3, count, packetWords));
        if (image is not null)
        {
            attributes.Add(new SceneAttributeStream("Texture name index", "nmt.psx.textureIndex", SceneAttributeDomain.Face,
                SceneAttributeComponentType.UInt32, 1, count, textureSlots));
            attributes.Add(new SceneAttributeStream("Packet UV slots", "nmt.psx.packetUv", SceneAttributeDomain.Face,
                SceneAttributeComponentType.UInt8, 8, count, packetUv));
        }
        if (extension != null)
        {
            attributes.Add(new SceneAttributeStream("Extra packet bytes used", "nmt.psx.packetTailSize", SceneAttributeDomain.Face,
                SceneAttributeComponentType.UInt8, 1, count, extensionSizes!));
            attributes.Add(new SceneAttributeStream("Extra packet words", "nmt.psx.packetTail", SceneAttributeDomain.Face,
                SceneAttributeComponentType.UInt32, 3, count, extension));
        }
        var encoding = image is null ? SceneColorEncoding.UnsignedByteNormalized : SceneColorEncoding.FloatingPoint;
        return new ScenePrimitive("packets", vertices, triangles, material, encoding,
            extrasJson: FormattableString.Invariant($$"""{"firstPacket":{{start}}}"""),
            skinInfluences: joints == null ? null : new SceneSkinInfluences(1, joints, Enumerable.Repeat(1f, joints.Count)))
        {
            Faces = new SceneFaceList(sizes, corners),
            PointIndices = new ScenePointIndices(mesh.Vertices.Count, sourcePoints, sourceDomainId: "psx.points"),
            Attributes = attributes
        };

        Vector3 PositionAndJoint(int point, out PsxCharacterMeshResolver.PsxResolvedVertex? resolved)
        {
            resolved = null;
            if (joints == null) return Position(mesh.Vertices[point]);
            resolved = PsxCharacterMeshResolver.ResolveVertex(file, meshIndex, (uint)point);
            joints.Add(resolved.SourceObjectIndex);
            return resolved.WorldPosition;
        }
    }

    private static Vector3 Position(PsxVertex vertex) => new(vertex.X, vertex.Y, vertex.Z);
}
