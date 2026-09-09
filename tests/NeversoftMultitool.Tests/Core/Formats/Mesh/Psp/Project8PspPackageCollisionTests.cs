using System.Buffers.Binary;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Collision;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using ParsedXbxScene = NeversoftMultitool.Core.Formats.Mesh.XbxScene.XbxScene;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class Project8PspPackageCollisionTests
{
    private const uint CollisionType = 0x72A6D78C;
    private const uint QbType = 0xA7F505C4;
    private const uint LastSentinel = 0xB524565F;

    private static readonly Vector3[] RenderableTriangle =
    [
        new(0, 0, 0),
        new(1, 0, 0),
        new(0, 1, 0)
    ];

    private static readonly Vector3[] DegenerateTriangle =
    [
        new(0, 0, 0),
        new(1, 0, 0),
        new(2, 0, 0)
    ];

    private static readonly Vector3[] DisjointTriangle =
    [
        new(100, 100, 100),
        new(101, 100, 100),
        new(100, 101, 100)
    ];

    [Fact]
    public void ExactPackage_OneRenderableAndOneAuthoredEmptyV10Collision_IsSelected()
    {
        var package = BuildPak(
            (CollisionType, BuildV10Collision(RenderableTriangle)),
            (CollisionType, BuildEmptyV10Collision()),
            (QbType, [0x01, 0x02, 0x03, 0x04]));

        Assert.True(CollisionOverlayResolver.TrySelectProject8PspPackageCollision(
            package,
            "z_test.pak.psp",
            BuildScene(RenderableTriangle),
            TestContext.Current.CancellationToken,
            out var companionName,
            out var collision));

        Assert.NotNull(collision);
        Assert.Equal(10, collision.Version);
        Assert.Equal(3, collision.TotalVertices);
        Assert.Equal(1, collision.TotalTriangles);
        Assert.StartsWith("z_test.pak.psp::", companionName, StringComparison.Ordinal);
        Assert.EndsWith(".col", companionName, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("no-col")]
    [InlineData("wrong-version")]
    [InlineData("malformed")]
    [InlineData("only-empty")]
    [InlineData("degenerate-nonempty")]
    [InlineData("disjoint-bounds")]
    [InlineData("multiple-renderable")]
    [InlineData("valid-plus-malformed")]
    [InlineData("valid-plus-invalid-index")]
    public void PackageGate_RejectsUnprovenOrAmbiguousTypedCollision(string profile)
    {
        var package = profile switch
        {
            "no-col" => BuildPak((QbType, [0x01, 0x02, 0x03, 0x04])),
            "wrong-version" => BuildPak((CollisionType, BuildWrongVersionCollision())),
            "malformed" => BuildPak((CollisionType, [10, 0, 0, 0])),
            "only-empty" => BuildPak((CollisionType, BuildEmptyV10Collision())),
            "degenerate-nonempty" => BuildPak(
                (CollisionType, BuildV10Collision(DegenerateTriangle))),
            "disjoint-bounds" => BuildPak(
                (CollisionType, BuildV10Collision(DisjointTriangle))),
            "multiple-renderable" => BuildPak(
                (CollisionType, BuildV10Collision(RenderableTriangle)),
                (CollisionType, BuildV10Collision(RenderableTriangle))),
            "valid-plus-malformed" => BuildPak(
                (CollisionType, BuildV10Collision(RenderableTriangle)),
                (CollisionType, [10, 0, 0, 0])),
            "valid-plus-invalid-index" => BuildPak(
                (CollisionType, BuildV10CollisionWithInvalidFace())),
            _ => throw new ArgumentOutOfRangeException(nameof(profile))
        };

        Assert.False(CollisionOverlayResolver.TrySelectProject8PspPackageCollision(
            package,
            "z_test.pak.psp",
            BuildScene(RenderableTriangle),
            TestContext.Current.CancellationToken,
            out var companionName,
            out var collision));
        Assert.Null(companionName);
        Assert.Null(collision);
    }

    [Fact]
    public void PackagePathSelector_MissingAndCaseVariantDuplicatesFailClosed()
    {
        var first = Path.Combine("build", "z_test.pak.psp");
        var duplicate = Path.Combine("build", "Z_TEST.PAK.PSP");

        Assert.Null(CollisionOverlayResolver.SelectUniqueProject8PspPackagePath(
            [], "z_test.pak.psp", TestContext.Current.CancellationToken));
        Assert.Equal(first, CollisionOverlayResolver.SelectUniqueProject8PspPackagePath(
            [first], "Z_TEST.PAK.PSP", TestContext.Current.CancellationToken));
        Assert.Null(CollisionOverlayResolver.SelectUniqueProject8PspPackagePath(
            [first, duplicate], "z_test.pak.psp", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("../z_test.pak.psp")]
    [InlineData("z_test.pak.ps2")]
    public void PackageGate_RejectsNonExactPspPackageBasenames(string packageName)
    {
        var package = BuildPak((CollisionType, BuildV10Collision(RenderableTriangle)));

        Assert.False(CollisionOverlayResolver.TrySelectProject8PspPackageCollision(
            package,
            packageName,
            BuildScene(RenderableTriangle),
            TestContext.Current.CancellationToken,
            out _,
            out _));
    }

    [Fact]
    public void PackageGate_PreCanceledToken_Throws()
    {
        var package = BuildPak((CollisionType, BuildV10Collision(RenderableTriangle)));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            CollisionOverlayResolver.TrySelectProject8PspPackageCollision(
                package,
                "z_test.pak.psp",
                BuildScene(RenderableTriangle),
                cancellation.Token,
                out _,
                out _));
    }

    [Fact]
    public void CollisionWriter_PreCanceledToken_DoesNotMutateDocument()
    {
        var collision = ColFile.Parse(
            BuildV10Collision(RenderableTriangle));
        var document = new ModelDocument { Name = "unchanged", TriangleCount = 7 };
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            CollisionGeometryWriter.PopulateCollision(
                document,
                collision,
                true,
                cancellationToken: cancellation.Token));
        Assert.Empty(document.Materials);
        Assert.Empty(document.Meshes);
        Assert.Empty(document.Nodes);
        Assert.Empty(document.Scenes);
        Assert.Equal(7, document.TriangleCount);
    }

    private static ParsedXbxScene BuildScene(IReadOnlyList<Vector3> positions)
    {
        return new ParsedXbxScene
        {
            Materials = [],
            Links = [],
            Sectors =
            [
                new XbxSector
                {
                    Meshes =
                    [
                        new XbxMesh
                        {
                            Vertices = positions
                                .Select(static position => new XbxVertex { Position = position })
                                .ToArray(),
                            FaceIndices = [0, 1, 2],
                            IsPreTriangulated = true
                        }
                    ]
                }
            ]
        };
    }

    private static byte[] BuildPak(params (uint Type, byte[] Data)[] entries)
    {
        const int entrySize = 0x20;
        var payloadOffset = checked((entries.Length + 1) * entrySize);
        var length = checked(payloadOffset + entries.Sum(static entry => entry.Data.Length));
        var package = new byte[length];
        var cursor = payloadOffset;
        for (var index = 0; index < entries.Length; index++)
        {
            var header = index * entrySize;
            BinaryPrimitives.WriteUInt32LittleEndian(
                package.AsSpan(header), entries[index].Type);
            BinaryPrimitives.WriteUInt32LittleEndian(
                package.AsSpan(header + 4), checked((uint)(cursor - header)));
            BinaryPrimitives.WriteUInt32LittleEndian(
                package.AsSpan(header + 8), checked((uint)entries[index].Data.Length));
            BinaryPrimitives.WriteUInt32LittleEndian(
                package.AsSpan(header + 0x14), checked(0x1000u + (uint)index));
            entries[index].Data.CopyTo(package, cursor);
            cursor += entries[index].Data.Length;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(
            package.AsSpan(entries.Length * entrySize), LastSentinel);
        return package;
    }

    private static byte[] BuildEmptyV10Collision()
    {
        var data = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(data, 10);
        return data;
    }

    private static byte[] BuildWrongVersionCollision()
    {
        var data = BuildEmptyV10Collision();
        BinaryPrimitives.WriteInt32LittleEndian(data, 9);
        return data;
    }

    private static byte[] BuildV10Collision(Vector3[] positions)
    {
        const int objectOffset = 32;
        const int vertexOffset = 96;
        const int intensityOffset = 132;
        const int faceOffset = 136;
        var data = new byte[146];
        BinaryPrimitives.WriteInt32LittleEndian(data, 10);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), 3);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(20), 3);

        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(objectOffset), 0x12345678);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(objectOffset + 6), 3);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(objectOffset + 8), 1);
        WriteVector3(data, objectOffset + 16, Vector3.Min(
            positions[0], Vector3.Min(positions[1], positions[2])));
        WriteVector3(data, objectOffset + 32, Vector3.Max(
            positions[0], Vector3.Max(positions[1], positions[2])));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(objectOffset + 48), 0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(objectOffset + 56), 0);

        for (var index = 0; index < positions.Length; index++)
        {
            WriteVector3(data, vertexOffset + index * 12, positions[index]);
        }

        data[intensityOffset] = 0xFF;
        data[intensityOffset + 1] = 0xFF;
        data[intensityOffset + 2] = 0xFF;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceOffset + 4), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceOffset + 6), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(faceOffset + 8), 2);
        return data;
    }

    private static byte[] BuildV10CollisionWithInvalidFace()
    {
        var data = BuildV10Collision(RenderableTriangle);
        Array.Resize(ref data, 156);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(32 + 8), 2);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(146 + 4), 0);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(146 + 6), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(146 + 8), 9);
        return data;
    }

    private static void WriteVector3(byte[] data, int offset, Vector3 value)
    {
        BinaryPrimitives.WriteInt32LittleEndian(
            data.AsSpan(offset), BitConverter.SingleToInt32Bits(value.X));
        BinaryPrimitives.WriteInt32LittleEndian(
            data.AsSpan(offset + 4), BitConverter.SingleToInt32Bits(value.Y));
        BinaryPrimitives.WriteInt32LittleEndian(
            data.AsSpan(offset + 8), BitConverter.SingleToInt32Bits(value.Z));
    }
}