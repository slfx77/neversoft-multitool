using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.Core.Formats.Mobile;

public sealed class ThugLevelCorpusTests(TestPaths paths)
{
    private static readonly int[] ExpectedLevelPackImageCounts = [40, 66, 66, 72, 76];

    // Expected hashes come from independent Pillow rendering and direct inspection
    // of tables derived from Java. They identify the rendered RGBA buffers.
    private static readonly string[][] TileHashes =
    [
        [
            "c1d524e5322bc0cb609c9b9fe3d5cdaf34b1e17206d6a3efd7c2fd2dedfb8023",
            "4ccd96aac78a22330b67841cc5831241349832098e18ecb4ebb8bca04bb1b0fb",
            "b391e8929ba43ef5dadc59e957f60ec3ddf7babf339c09772c9b7c1142d977f2",
            "439603c005eeef1f0a4e491c77140efd97ffc82388f5e7ada41528dacd344b45",
            "7b68e145d800b06b7767b90cf0206dc8b3b74f3bac4aa381cd89dbcbe39853d0"
        ],
        [
            "4f81948d7129ec1ef9d8c8e22d0c34942287e7d544d5170489ba4f05e79fcbae",
            "7ca84aecd1ff19dfa016030763faccb12e9e7468d9474898ce949e63f8e14198",
            "4c12ff67d6a79456d4fe870cd449b3f8ea81960d58d63f0c62c2dd208a4a8f2a",
            "77b37c61751473a387ec6500f136761399b6fa6142bb761c8ecbd310f6a03d2c",
            "b9d2c9e4cdf286d7e717e59bf1a5cc8511d52a53f7aa68e1a29e40a0f4825a48"
        ]
    ];

    private static readonly string[][] PoseHashes =
    [
        [
            "f69f75d8cd06af4939658b239c042480d36b42439dc407ce9987c7e748a8ba94",
            "7e481c4e0969fd609201e858a5dd9d28d68b5f6440a4bd49cc46f759b418bde8",
            "7ebce540f03e3da6d161673b1bec5fcc64eaf01759b9aa2aa7df462eaefedcf9",
            "ffe3129b2fd32f551ef12d9055d3480701a67af2df61604879d466e565424682",
            "24bb0a17f2a866ffb247dbb023f6316359c53452b334cfa15362f10b0890a881"
        ],
        [
            "7d570f4f59cb5da3e9da9df9e93bd11d2a28e9bcd1f776900041ea3e2dd64378",
            "2c634b5a0be18ded9ac73ac8821db2776b42fa5e441b3b5986d896b395caed41",
            "ddc9455f530e43827d1053d97df92d6a444392123cd5c9e7c393f9af5e97fc0b",
            "1aaaf31f0ffb370ec50305415b61e7081bb42cf90fcd1421b8f442230c7ae231",
            "f008d437af571f33d7495b51e2e38b6441d26f9a593d1c1b061a412b4aab23ac"
        ]
    ];

    private static readonly string[][] SceneHashes =
    [
        [
            "fe943b960418d3a5b75d6152e34629682ac0253dcb8509fac46b81b0464bd8f2",
            "330c5d7ae747b65a5dfab8e072cf9611934f37700215c5d0de69e3fae84a9724",
            "a46d0474fed6df1b350f521b300bb9f2f1557d1690f63cd030e863008d2dfb97",
            "b3e68fd03315c5ef3cec70662f9ed864d089803a4132d0026ac65d574815895e",
            "c8fcd80c937dfef0fc656ac1cb87c77b6d0fe3762e75d50f2d6fc24a32b442c0"
        ],
        [
            "18a7137bfb295eb6f0c0c2629e17d3d3d94a8156570c4670aaf8e537cd4457e0",
            "546bf7a83e1408bcb300e6a0564f667a664de8056882f4af4be787419f17a0ce",
            "d40923877e2cdf3e3bc251ee94bfb8db94fbee00c3f74d40f3d23e8ff799f553",
            "68fe21fe778b4d8bccb30cc73d1547c23b71ca16b79b4695f7618f775b4370cb",
            "90a5b0428c82ed985e0a10bc71e58af2e71ea7e50f7c2e5a6cb382f7771f8e74"
        ]
    ];

    [CorpusFact]
    public void AllSixScreenPackages_CloseAllMapAndPlacementReferencesAndMatchTenSceneGoldens()
    {
        var root = paths.SampleBuildsDir;
        Assert.SkipWhen(root == null || !File.Exists(Path.Combine(root, "mobile-catalog.json")),
            "Imported THUG Screen corpus unavailable.");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "mobile-catalog.json")));
        var packages = catalog.RootElement.GetProperty("variants").EnumerateArray()
            .Where(item => item.GetProperty("status").GetString() == "imported" &&
                           item.GetProperty("title").GetProperty("platform").GetString() == "J2ME")
            .SelectMany(item => Directory.GetFiles(Path.Combine(root, item.GetProperty("outputPath").GetString()!),
                "anim.anm", SearchOption.AllDirectories))
            .Select(path => Path.Combine(Path.GetDirectoryName(path)!, "levels.lvl")).ToArray();
        Assert.Equal(6, packages.Length);
        foreach (var path in packages)
        {
            var file = ThugLevelFile.Read(new FileSystemAssetSource(path));
            var family = file.IsLevelPack ? 1 : 0;
            Assert.Equal(path.Contains("Underground Level Pack", StringComparison.Ordinal), file.IsLevelPack);
            Assert.Equal(5, file.Levels.Count);
            Assert.Equal(36, file.ObjectTypes.Count);
            Assert.Equal(file.IsLevelPack ? ExpectedLevelPackImageCounts : [55, 75, 96, 92, 95],
                file.Levels.Select(level => level.Objects.Count));
            foreach (var level in file.Levels)
            {
                var expectedTileSet = (file.IsLevelPack, level.Index % 2) switch
                {
                    (true, 0) => "garden",
                    (true, _) => "frisco",
                    (false, 0) => "beach",
                    (false, _) => "street"
                };
                Assert.Equal(expectedTileSet, level.TileSet.Name);
                Assert.Equal(!file.IsLevelPack, level.Backdrop != null);
                Assert.Single(level.Objects, item => item.Type == 0);
                var view = new ThugSceneView(0, 0, level.PixelWidth, level.PixelHeight);
                var scene = ThugLevelRenderer.Render(file, level, view);
                Assert.Equal(TileHashes[family][level.Index], Hash(scene.Tiles));
                Assert.Equal(SceneHashes[family][level.Index], Hash(scene.Composite));
                Assert.Equal(level.Objects.Count, scene.Poses.Count);
                Assert.Equal(level.Objects.Count, scene.DrawOrder.Distinct().Count());
                Assert.All(scene.Poses, pose =>
                {
                    Assert.False(pose.Deleted);
                    Assert.NotNull(pose.SpriteIndex);
                    Assert.InRange(pose.SpriteIndex!.Value, 0, file.Sprites.Sprites.Count - 1);
                });
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var bytes = new byte[4];
                foreach (var pose in scene.Poses)
                {
                    foreach (var value in new[]
                         {
                             pose.SpriteIndex!.Value, pose.X, pose.Y, pose.Depth, pose.ScreenX, pose.ScreenY,
                             pose.Flags, pose.EventFlags
                         })
                    {
                        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
                        digest.AppendData(bytes);
                    }
                }

                Assert.Equal(PoseHashes[family][level.Index], Convert.ToHexStringLower(digest.GetHashAndReset()));
                var raw = level.Objects[0];
                Assert.Equal(raw.X - raw.Depth, raw.ScreenX);
                Assert.Equal(raw.AdjustedY + raw.Depth + level.PixelHeight + file.ObjectTypes[raw.Type].Fields[1],
                    raw.ScreenY);
            }
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}