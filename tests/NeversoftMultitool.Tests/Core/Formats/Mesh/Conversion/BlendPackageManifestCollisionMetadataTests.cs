using NeversoftMultitool.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class BlendPackageManifestCollisionMetadataTests
{
    [Fact]
    public void ToDictionary_SerializesCollisionMetadata()
    {
        var dictionary = NativeRenderMetadataJson.ToDictionary(
            new CollisionRenderMetadata(17));

        Assert.Equal(["kind", "objectCount"], dictionary.Keys.ToArray());
        Assert.Equal("collision", dictionary["kind"]);
        Assert.Equal(17, dictionary["objectCount"]);
    }

    [Fact]
    public void ToDictionary_SerializesCollisionOverlayMetadata()
    {
        var dictionary = NativeRenderMetadataJson.ToDictionary(
            new CollisionOverlayRenderMetadata(
                "warehouse.col.xbx",
                23,
                456));

        Assert.Equal(
            ["kind", "companionName", "objectCount", "triangleCount"],
            dictionary.Keys.ToArray());
        Assert.Equal("collision-overlay", dictionary["kind"]);
        Assert.Equal("warehouse.col.xbx", dictionary["companionName"]);
        Assert.Equal(23, dictionary["objectCount"]);
        Assert.Equal(456, dictionary["triangleCount"]);
    }

    [Fact]
    public void ToDictionary_SerializesRwBspCollisionFlagsMetadata()
    {
        var dictionary = NativeRenderMetadataJson.ToDictionary(
            new RwBspCollisionFlagsRenderMetadata(0xBEEF));

        Assert.Equal(["kind", "collisionFlags"], dictionary.Keys.ToArray());
        Assert.Equal("rw_bsp_collision_flags", dictionary["kind"]);
        Assert.Equal((ushort)0xBEEF, dictionary["collisionFlags"]);
    }

    [Fact]
    public void ToDictionary_SerializesPsxCollisionFlagsMetadata()
    {
        var dictionary = NativeRenderMetadataJson.ToDictionary(
            new PsxCollisionFlagsRenderMetadata(
                0x1234,
                true));

        Assert.Equal(
            ["kind", "collisionFlags", "loaderInvisible", "collisionDialect", "collisionClass", "collisionColor"],
            dictionary.Keys.ToArray());
        Assert.Equal("psx_collision_flags", dictionary["kind"]);
        Assert.Equal((ushort)0x1234, dictionary["collisionFlags"]);
        Assert.True(Assert.IsType<bool>(dictionary["loaderInvisible"]));
        // 0x1234 carries the shared camera bit and no trigger bit.
        Assert.Equal("generic", dictionary["collisionDialect"]);
        Assert.Equal("solidCameraBlocking", dictionary["collisionClass"]);
        Assert.Equal("#00FFAA", dictionary["collisionColor"]);
    }

    [Fact]
    public void ToDictionary_SerializesThpsPsxCollisionClass()
    {
        var dictionary = NativeRenderMetadataJson.ToDictionary(
            new PsxCollisionFlagsRenderMetadata(0x0180, false, PsxCollisionDialect.Thps));

        Assert.Equal("thps", dictionary["collisionDialect"]);
        Assert.Equal("wallNoRide", dictionary["collisionClass"]);
        Assert.Equal("#FF3333", dictionary["collisionColor"]);
    }

    [Fact]
    public void ToDictionary_SerializesNgcCollisionMetadata()
    {
        var dictionary = NativeRenderMetadataJson.ToDictionary(
            new NgcCollisionRenderMetadata(
                "school2.col.dat",
                "scene-positions",
                31,
                789));

        Assert.Equal(
            ["kind", "companionName", "positionPoolKind", "objectCount", "triangleCount"],
            dictionary.Keys.ToArray());
        Assert.Equal("ngc-collision-binding", dictionary["kind"]);
        Assert.Equal("school2.col.dat", dictionary["companionName"]);
        Assert.Equal("scene-positions", dictionary["positionPoolKind"]);
        Assert.Equal(31, dictionary["objectCount"]);
        Assert.Equal(789, dictionary["triangleCount"]);
    }
}