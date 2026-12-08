// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Numerics;

namespace NeversoftMultitool.Core.Formats.Collision;

/// <summary>Reads triangle meshes and primitive compounds from retail console collision.</summary>
internal static class HavokCollisionFile
{
    internal static readonly string[] Suffixes = [".hkc.ps3", ".mhkc.ps3", ".hkc.xen", ".mhkc.xen"];
    internal const string DisplayFormat = "Havok Collision";
    internal const int HeaderProbeBytes = 0x38;
    private const int MaxBytes = 16 * 1024 * 1024;
    private const int MaxShapeDepth = 16;
    private const int MaxSurfaces = 4096;

    internal static bool IsName(string name) =>
        Suffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

    internal sealed record Surface(Vector3[] Vertices, int[] Indices, HavokCollisionCylinder? Cylinder = null,
        HavokCollisionSphere? Sphere = null, HavokCollisionCapsule? Capsule = null);
    private readonly record struct ArrayRange(int Start, int Count);
    internal readonly record struct ShapeTransform(Vector3 X, Vector3 Y, Vector3 Z, Vector3 Translation)
    {
        internal bool IsIdentity =>
            X == Vector3.UnitX && Y == Vector3.UnitY && Z == Vector3.UnitZ && Translation == Vector3.Zero;

        internal Vector3 ApplyDirection(Vector3 value) => X * value.X + Y * value.Y + Z * value.Z;

        internal Vector3 Apply(Vector3 value) => ApplyDirection(value) + Translation;

        internal ShapeTransform WithChild(ShapeTransform child) =>
            new(ApplyDirection(child.X), ApplyDirection(child.Y), ApplyDirection(child.Z), Apply(child.Translation));
    }

    internal static Surface[] Read(AssetSource source, CancellationToken token,
        IReadOnlyDictionary<uint, Matrix4x4?>? project8ObjectOverrides = null)
    {
        using var input = source.OpenRead(token);
        if (input.Length > MaxBytes)
        {
            throw new InvalidDataException("The Havok collision exceeds the supported source size.");
        }
        var bytes = new byte[(int)input.Length];
        input.ReadExactly(bytes);
        return Read(bytes, token, project8ObjectOverrides);
    }

    internal static Surface[] Read(ReadOnlyMemory<byte> data, CancellationToken token,
        IReadOnlyDictionary<uint, Matrix4x4?>? project8ObjectOverrides = null)
    {
        var pack = HavokCollisionPackfile.Read(data, token);
        if (project8ObjectOverrides is not null && (pack.IsProvingGround || pack.IsXbox360))
        {
            throw new NotSupportedException("The selected object overrides require Project 8 PS3 collision.");
        }
        var selected = project8ObjectOverrides is null ? null : new HashSet<uint>();
        var physics = ReadPhysicsRoot(pack);
        var systems = ReadArray(pack, physics + 0x0C, sizeof(int));
        var surfaces = new List<Surface>();
        for (var systemIndex = 0; systemIndex < systems.Count; systemIndex++)
        {
            token.ThrowIfCancellationRequested();
            var system = GetObject(pack, systems.Start + systemIndex * sizeof(int), "hkPhysicsSystem");
            if (ReadCount(pack, system + 0x14) != 0 || ReadCount(pack, system + 0x20) != 0)
            {
                throw new NotSupportedException("Havok constraints and actions are unsupported.");
            }
            var bodies = ReadArray(pack, system + 8, sizeof(int));
            for (var bodyIndex = 0; bodyIndex < bodies.Count; bodyIndex++)
            {
                var body = GetObject(pack, bodies.Start + bodyIndex * sizeof(int), "hkRigidBody");
                ReadOwnerShape(pack, body, 0xB0, surfaces, token, project8ObjectOverrides, selected);
            }
            var phantoms = ReadArray(pack, system + 0x2C, sizeof(int));
            for (var phantomIndex = 0; phantomIndex < phantoms.Count; phantomIndex++)
            {
                var phantom = GetObject(pack, phantoms.Start + phantomIndex * sizeof(int), "hkSimpleShapePhantom");
                ReadOwnerShape(pack, phantom, 0x70, surfaces, token);
            }
        }
        if (surfaces.Count == 0)
        {
            throw new InvalidDataException("This Havok collision file has no supported triangle surfaces.");
        }
        return surfaces.ToArray();
    }

    private static int ReadPhysicsRoot(HavokCollisionPackfile pack)
    {
        if (pack.IsProvingGround)
        {
            return 0;
        }
        var variants = ReadArray(pack, 0, 16);
        if (variants.Count != 1)
        {
            throw new NotSupportedException("Expected one Project 8 Havok physics container variant.");
        }
        return GetObject(pack, variants.Start + 8, "hkPhysicsData");
    }

    private static void ReadOwnerShape(HavokCollisionPackfile pack, int owner, int transformOffset,
        List<Surface> surfaces, CancellationToken token,
        IReadOnlyDictionary<uint, Matrix4x4?>? overrides = null, HashSet<uint>? selected = null)
    {
        var transform = ReadTransform(pack, owner + transformOffset);
        var shapeOffset = pack.IsProvingGround ? 0x10 : 0x1C;
        var shape = ReadPointer(pack, owner + shapeOffset);
        if (overrides is not null && pack.ClassAt(shape) == "hkMoppBvTreeShape")
        {
            var key = BinaryPrimitives.ReadUInt32BigEndian(pack.Data(shape + 8, sizeof(uint)));
            if (overrides.TryGetValue(key, out var placement))
            {
                // The authored Training bodies are local-space, mesh-backed trees.
                if (!transform.IsIdentity || !selected!.Add(key))
                {
                    throw new InvalidDataException("The selected Project 8 collision owner is ambiguous or already placed.");
                }
                _ = GetObject(pack, shape + 0x10, "hkStorageMeshShape");
                _ = GetObject(pack, shape + 0x14, "hkMoppCode");
                if (placement is not { } matrix)
                {
                    return;
                }
                transform = new ShapeTransform(Vector3.TransformNormal(Vector3.UnitX, matrix),
                    Vector3.TransformNormal(Vector3.UnitY, matrix), Vector3.TransformNormal(Vector3.UnitZ, matrix),
                    matrix.Translation);
            }
        }
        ReadShape(pack, shape, transform, surfaces, 0, token);
    }

    internal static ShapeTransform ReadTransform(HavokCollisionPackfile pack, int address)
    {
        var matrix = pack.Data(address, 64);
        return new ShapeTransform(ReadVector(matrix), ReadVector(matrix[16..]), ReadVector(matrix[32..]),
            ReadVector(matrix[48..]));
    }

    private static void ReadShape(HavokCollisionPackfile pack, int shape, ShapeTransform transform,
        List<Surface> surfaces, int depth, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (depth >= MaxShapeDepth || surfaces.Count >= MaxSurfaces)
        {
            throw new InvalidDataException("The Havok shape hierarchy exceeds the supported size.");
        }

        switch (pack.ClassAt(shape))
        {
            case "hkMoppBvTreeShape" when pack.IsProvingGround:
                ReadProvingGroundMesh(pack, shape, transform, surfaces, depth, token);
                break;
            case "hkMoppBvTreeShape":
                ReadProject8Tree(pack, shape, transform, surfaces, depth, token);
                break;
            case "hkListShape":
                ReadList(pack, shape, transform, surfaces, depth, token);
                break;
            case "hkConvexTransformShape":
                if (!pack.IsProvingGround && !pack.IsXbox360 &&
                    HavokCollisionCapsule.TryReadWrapped(pack, shape, transform) is { } capsule)
                {
                    surfaces.Add(capsule.CreatePreviewSurface());
                    break;
                }
                RequireSharpConvexShape(pack, shape);
                var childTransform = transform.WithChild(ReadTransform(pack, shape + 0x20));
                var pointerOffset = pack.IsProvingGround ? 0x18 : 0x14;
                ReadShape(pack, ReadPointer(pack, shape + pointerOffset), childTransform, surfaces, depth + 1, token);
                break;
            case "hkConvexTranslateShape" when !pack.IsProvingGround:
                surfaces.Add(ReadTranslatedSphere(pack, shape, transform));
                break;
            case "hkBoxShape":
                surfaces.Add(ReadBox(pack, shape, transform));
                break;
            case "hkCylinderShape":
                surfaces.Add(ReadCylinder(pack, shape, transform));
                break;
            default:
                throw new NotSupportedException($"Unsupported Havok collision shape {pack.ClassAt(shape) ?? "none"}.");
        }
    }

    private static void ReadList(HavokCollisionPackfile pack, int shape, ShapeTransform transform,
        List<Surface> surfaces, int depth, CancellationToken token)
    {
        var stride = pack.IsProvingGround ? 16 : 8;
        var children = ReadArray(pack, shape + (pack.IsProvingGround ? 0x18 : 0x14), stride);
        if (children.Count == 0)
        {
            throw new InvalidDataException("A Havok list shape has no children.");
        }
        if (pack.IsProvingGround && (children.Count > 256 || pack.Data(shape + 0x50, 32).ContainsAnyExcept(byte.MaxValue)))
        {
            throw new NotSupportedException("Proving Ground lists require the all-enabled child mask.");
        }
        for (var i = 0; i < children.Count; i++)
        {
            ReadShape(pack, ReadPointer(pack, children.Start + i * stride), transform, surfaces, depth + 1, token);
        }
    }

    private static Surface ReadBox(HavokCollisionPackfile pack, int shape, ShapeTransform transform)
    {
        RequireSharpConvexShape(pack, shape);
        var half = ReadVector(pack.Data(shape + (pack.IsProvingGround ? 0x20 : 0x10), 12));
        if (half.X <= 0 || half.Y <= 0 || half.Z <= 0)
        {
            throw new InvalidDataException("The Havok box has invalid half extents.");
        }

        Vector3[] corners =
        [
            new(-half.X, -half.Y, -half.Z), new(half.X, -half.Y, -half.Z),
            new(half.X, half.Y, -half.Z), new(-half.X, half.Y, -half.Z),
            new(-half.X, -half.Y, half.Z), new(half.X, -half.Y, half.Z),
            new(half.X, half.Y, half.Z), new(-half.X, half.Y, half.Z)
        ];
        for (var i = 0; i < corners.Length; i++)
        {
            corners[i] = RequireFinite(transform.Apply(corners[i]));
        }
        return new Surface(corners,
        [
            0, 3, 2, 0, 2, 1, 4, 5, 6, 4, 6, 7,
            0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2,
            0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5
        ]);
    }

    private static void RequireSharpConvexShape(HavokCollisionPackfile pack, int shape)
    {
        if (ReadConvexRadius(pack, shape) != 0)
        {
            throw new NotSupportedException("Havok primitives with a nonzero convex radius are unsupported.");
        }
    }

    internal static float ReadConvexRadius(HavokCollisionPackfile pack, int shape) =>
        BinaryPrimitives.ReadSingleBigEndian(pack.Data(shape + (pack.IsProvingGround ? 0x10 : 0x0C), sizeof(float)));

    private static Surface ReadTranslatedSphere(HavokCollisionPackfile pack, int shape, ShapeTransform transform)
    {
        var child = GetObject(pack, shape + 0x14, "hkSphereShape");
        var radius = ReadConvexRadius(pack, child);
        var translation = pack.Data(shape + 0x20, 16);
        // These Project 8 wrappers repeat the child's sphere radius and add only an XYZ translation.
        if (!transform.IsIdentity || BinaryPrimitives.ReadUInt32BigEndian(translation[12..]) != 0 ||
            !float.IsFinite(radius) || radius <= 0 || ReadConvexRadius(pack, shape) != radius)
        {
            throw new NotSupportedException("This Havok translated sphere has an unsupported transform or convex radius.");
        }
        return new HavokCollisionSphere(ReadVector(translation), radius).CreatePreviewSurface();
    }

    private static Surface ReadCylinder(HavokCollisionPackfile pack, int shape, ShapeTransform transform)
    {
        var radius = BinaryPrimitives.ReadSingleBigEndian(
            pack.Data(shape + (pack.IsProvingGround ? 0x14 : 0x10), sizeof(float)));
        var margin = ReadConvexRadius(pack, shape);
        if (!float.IsFinite(radius) || radius <= 0 || !float.IsFinite(margin) || margin < 0)
        {
            throw new InvalidDataException("The Havok cylinder has an invalid radius or convex margin.");
        }

        var cylinder = new HavokCollisionCylinder(
            RequireFinite(transform.Apply(ReadVector(pack.Data(shape + 0x20, 12)))),
            RequireFinite(transform.Apply(ReadVector(pack.Data(shape + 0x30, 12)))),
            RequireFinite(transform.ApplyDirection(ReadVector(pack.Data(shape + 0x40, 12)))),
            RequireFinite(transform.ApplyDirection(ReadVector(pack.Data(shape + 0x50, 12)))),
            radius, margin);
        return cylinder.CreatePreviewSurface();
    }

    private static void ReadProject8Tree(HavokCollisionPackfile pack, int tree, ShapeTransform transform,
        List<Surface> surfaces, int depth, CancellationToken token)
    {
        _ = GetObject(pack, tree + 0x14, "hkMoppCode");
        var child = ReadPointer(pack, tree + 0x10);
        if (pack.ClassAt(child) == "hkListShape")
        {
            // The native tree indexes this shape collection. Its children and their transforms
            // supply the preview surfaces, as the storage subparts do for a mesh-backed tree.
            ReadShape(pack, child, transform, surfaces, depth + 1, token);
            return;
        }

        var mesh = GetObject(pack, tree + 0x10, "hkStorageMeshShape");
        var scale = ReadVector(pack.Data(mesh + 0x20, 12));

        const int subpartStride = 0x30;
        var subparts = ReadArray(pack, mesh + 0x34, subpartStride);
        var storage = ReadArray(pack, mesh + 0x50, sizeof(int));
        if (subparts.Count == 0 || subparts.Count != storage.Count)
        {
            throw new InvalidDataException("The Havok subpart descriptors do not match their storage objects.");
        }
        if (subparts.Count > MaxSurfaces - surfaces.Count)
        {
            throw new InvalidDataException("The Havok collision has too many mesh subparts.");
        }

        for (var i = 0; i < subparts.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var address = GetObject(pack, storage.Start + i * sizeof(int), "hkStorageMeshShapeSubpartStorage");
            var descriptor = pack.Data(subparts.Start + i * subpartStride, subpartStride);
            surfaces.Add(ReadSurface(pack, address, descriptor, scale, transform, token));
        }
    }

    private static void ReadProvingGroundMesh(HavokCollisionPackfile pack, int tree, ShapeTransform transform,
        List<Surface> surfaces, int depth, CancellationToken token)
    {
        var mesh = GetObject(pack, tree + 0x14, "hkNxStorageExtendedMeshShape");
        _ = GetObject(pack, tree + 0x18, "hkMoppCode");
        if (ReadVector(pack.Data(mesh + 0x20, 12)) != Vector3.One)
        {
            throw new NotSupportedException("Scaled Proving Ground extended meshes are unsupported.");
        }

        const int triangleStride = 0x40;
        const int shapeStride = 0x80;
        var triangleParts = ReadArray(pack, mesh + 0x50, triangleStride);
        var shapeParts = ReadArray(pack, mesh + 0x58, shapeStride);
        var meshStorageOffset = pack.IsXbox360 ? 0xC0 : 0xB4;
        var meshStorage = ReadArray(pack, mesh + meshStorageOffset, sizeof(int));
        var shapeStorage = ReadArray(pack, mesh + meshStorageOffset + 0x0C, sizeof(int));
        if (triangleParts.Count != meshStorage.Count || shapeParts.Count != shapeStorage.Count ||
            triangleParts.Count + shapeParts.Count == 0)
        {
            throw new InvalidDataException("The Proving Ground subparts do not match their storage objects.");
        }
        if (triangleParts.Count > MaxSurfaces - surfaces.Count)
        {
            throw new InvalidDataException("The Havok collision has too many mesh subparts.");
        }

        for (var i = 0; i < triangleParts.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var storage = GetObject(pack, meshStorage.Start + i * sizeof(int), "hkNxStorageExtendedMeshShapeMeshSubpartStorage");
            var descriptor = pack.Data(triangleParts.Start + i * triangleStride, triangleStride);
            surfaces.Add(ReadProvingGroundTriangles(pack, storage, descriptor, transform, token));
        }
        for (var i = 0; i < shapeParts.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var storage = GetObject(pack, shapeStorage.Start + i * sizeof(int), "hkNxStorageExtendedMeshShapeShapeSubpartStorage");
            ReadProvingGroundPrimitives(pack, shapeParts.Start + i * shapeStride, storage, transform, surfaces,
                depth, token);
        }
    }

    private static Surface ReadProvingGroundTriangles(HavokCollisionPackfile pack, int storage,
        ReadOnlySpan<byte> descriptor, ShapeTransform transform, CancellationToken token)
    {
        const int vertexStride = 16;
        const int indexStride = 8;
        if (HavokCollisionPackfile.ReadInt(descriptor[0x18..]) != vertexStride ||
            HavokCollisionPackfile.ReadInt(descriptor[0x34..]) != indexStride || descriptor[0x38] != 1 ||
            descriptor[0x39] != 0 || descriptor.Slice(0x20, 16).ContainsAnyExcept((byte)0))
        {
            throw new NotSupportedException("Unsupported Proving Ground triangle stride, winding, or extrusion.");
        }

        var triangleCount = HavokCollisionPackfile.ReadInt(descriptor[0x10..]);
        var vertexCount = HavokCollisionPackfile.ReadInt(descriptor[0x1C..]);
        var vertexArray = ReadArray(pack, storage + 8, vertexStride);
        var indexArray = ReadArray(pack, storage + 0x14, sizeof(ushort));
        if (vertexCount <= 0 || triangleCount <= 0 || vertexCount != vertexArray.Count ||
            (long)triangleCount * 4 != indexArray.Count || ReadCount(pack, storage + 0x20) != 0)
        {
            throw new InvalidDataException("The Proving Ground mesh counts do not match the stored vertices and indices.");
        }

        var vertices = new Vector3[vertexCount];
        for (var i = 0; i < vertices.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            vertices[i] = RequireFinite(transform.Apply(ReadVector(pack.Data(vertexArray.Start + i * vertexStride, 12))));
        }
        var indices = new int[triangleCount * 3];
        for (var i = 0; i < triangleCount; i++)
        {
            token.ThrowIfCancellationRequested();
            // The fourth 16-bit lane is outside the triangle and can be nonzero.
            var record = pack.Data(indexArray.Start + i * indexStride, indexStride);
            for (var corner = 0; corner < 3; corner++)
            {
                var index = BinaryPrimitives.ReadUInt16BigEndian(record[(corner * sizeof(ushort))..]);
                if (index >= vertexCount)
                {
                    throw new InvalidDataException("The Havok triangle references a vertex outside its storage subpart.");
                }
                indices[i * 3 + corner] = index;
            }
        }
        return new Surface(vertices, indices);
    }

    private static void ReadProvingGroundPrimitives(HavokCollisionPackfile pack, int descriptor, int storage,
        ShapeTransform transform, List<Surface> surfaces, int depth, CancellationToken token)
    {
        var transformFlags = pack.Data(descriptor + 0x18, 2);
        // ShapesSubpart stores offsetSet and rotationSet as booleans. The retail
        // Skate Lounge sets both on its identity subpart; child shapes own their transforms.
        if (transformFlags[0] > 1 || transformFlags[1] > 1 || !ReadTransform(pack, descriptor + 0x20).IsIdentity)
        {
            throw new NotSupportedException("Unsupported Proving Ground primitive subpart transform or invalid boolean flags.");
        }

        var children = ReadArray(pack, descriptor + 0x10, sizeof(int));
        var duplicates = ReadArray(pack, storage + 8, sizeof(int));
        if (children.Count == 0 || children.Count != duplicates.Count)
        {
            throw new InvalidDataException("The Proving Ground primitive subpart has inconsistent child arrays.");
        }
        for (var i = 0; i < children.Count; i++)
        {
            var child = ReadPointer(pack, children.Start + i * sizeof(int));
            if (child != ReadPointer(pack, duplicates.Start + i * sizeof(int)))
            {
                throw new InvalidDataException("The Proving Ground primitive descriptor and storage point to different children.");
            }
            ReadShape(pack, child, transform, surfaces, depth + 1, token);
        }
    }

    private static Surface ReadSurface(HavokCollisionPackfile pack, int storage, ReadOnlySpan<byte> descriptor,
        Vector3 scale, ShapeTransform transform, CancellationToken token)
    {
        var indexSize = descriptor[0x10] switch
        {
            1 => sizeof(ushort),
            2 => sizeof(uint),
            _ => throw new NotSupportedException("Unsupported Havok triangle index type.")
        };
        if (HavokCollisionPackfile.ReadInt(descriptor[4..]) != 12 ||
            HavokCollisionPackfile.ReadInt(descriptor[0x14..]) != indexSize * 3)
        {
            throw new NotSupportedException("Expected Havok float triples and tightly packed triangle index triples.");
        }
        var vertexCount = HavokCollisionPackfile.ReadInt(descriptor[8..]);
        var triangleCount = HavokCollisionPackfile.ReadInt(descriptor[0x18..]);
        var vertexArray = ReadArray(pack, storage + 8, sizeof(float));
        var indexArray = ReadArray(pack, storage + (indexSize == sizeof(ushort) ? 0x14 : 0x20), indexSize);
        if (vertexCount <= 0 || triangleCount <= 0 || (long)vertexCount * 3 != vertexArray.Count ||
            (long)triangleCount * 3 != indexArray.Count)
        {
            throw new InvalidDataException("The Havok mesh counts do not match their vertex and index arrays.");
        }

        var vertices = new Vector3[vertexCount];
        for (var i = 0; i < vertices.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            vertices[i] = RequireFinite(transform.Apply(ReadVector(pack.Data(vertexArray.Start + i * 12, 12)) * scale));
        }
        var indices = new int[indexArray.Count];
        for (var i = 0; i < indices.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var index = pack.Data(indexArray.Start + i * indexSize, indexSize);
            var value = indexSize == sizeof(ushort) ? BinaryPrimitives.ReadUInt16BigEndian(index) : BinaryPrimitives.ReadUInt32BigEndian(index);
            if (value >= vertices.Length)
            {
                throw new InvalidDataException("The Havok triangle references a vertex outside its storage subpart.");
            }
            indices[i] = (int)value;
        }
        return new Surface(vertices, indices);
    }

    private static ArrayRange ReadArray(HavokCollisionPackfile pack, int pointerSlot, int elementStride)
    {
        var count = ReadCount(pack, pointerSlot);
        if (count == 0)
        {
            return default;
        }
        var start = pack.DataPointerAt(pointerSlot) ?? throw new InvalidDataException("A Havok array has no storage fixup.");
        _ = pack.Data(start, checked(count * elementStride));
        return new ArrayRange(start, count);
    }

    private static int ReadCount(HavokCollisionPackfile pack, int pointerSlot)
    {
        var count = HavokCollisionPackfile.ReadInt(pack.Data(pointerSlot + sizeof(int), sizeof(int)));
        return count is >= 0 and <= MaxBytes / sizeof(int)
            ? count : throw new InvalidDataException("Invalid Havok array element count.");
    }

    private static int GetObject(HavokCollisionPackfile pack, int pointerSlot, string expectedClass)
    {
        var address = ReadPointer(pack, pointerSlot);
        if (pack.ClassAt(address) != expectedClass)
        {
            throw new NotSupportedException($"Expected Havok class {expectedClass}, found {pack.ClassAt(address) ?? "none"}.");
        }
        return address;
    }

    private static int ReadPointer(HavokCollisionPackfile pack, int slot) =>
        pack.DataPointerAt(slot) ?? throw new InvalidDataException("A Havok object has no storage fixup.");

    internal static Vector3 ReadVector(ReadOnlySpan<byte> bytes) =>
        RequireFinite(new Vector3(BinaryPrimitives.ReadSingleBigEndian(bytes),
            BinaryPrimitives.ReadSingleBigEndian(bytes[4..]), BinaryPrimitives.ReadSingleBigEndian(bytes[8..])));

    private static Vector3 RequireFinite(Vector3 value)
    {
        if (!float.IsFinite(value.X) || !float.IsFinite(value.Y) || !float.IsFinite(value.Z))
        {
            throw new InvalidDataException("The Havok mesh contains a nonfinite position or transform.");
        }
        return value;
    }
}
