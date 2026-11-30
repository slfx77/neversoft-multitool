using NeversoftMultitool.Tests.Helpers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Mobile;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PgSceneCommandTests(TestPaths paths)
{
    private static readonly string[] ExpectedOutputPaths =
    [
        "scene-data.json", "resources/resource_153.bin", "area_11/scene.json", "area_11/layer_05.png"
    ];

    [CorpusFact]
    public void NativeExportRetainsImagesResourcesSourceRoutesAndDrawPlan()
    {
        WithOriginal("06fc", (input, output) =>
        {
            Assert.Equal(0, PgSceneCommand.Execute(input, output, 0, -777, -333));
            var source = PgSceneSource.Read(input);
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "scene-data.json")));
            var root = manifest.RootElement;
            Assert.Equal(1, root.GetProperty("schemaVersion").GetInt32());
            Assert.Equal(source.PackageSha256, root.GetProperty("sourceSha256").GetString());
            Assert.True(root.GetProperty("knownOriginalPackage").GetBoolean());
            Assert.Equal(12, root.GetProperty("data").GetProperty("areas").GetArrayLength());
            Assert.Equal(source.Resources.Count, root.GetProperty("resourceRoutes").GetArrayLength());
            Assert.Equal(1, root.GetProperty("views").GetArrayLength());
            Assert.Equal(-777, root.GetProperty("views")[0].GetProperty("camera").GetProperty("x").GetInt32());
            foreach (var resource in source.Data.Resources)
            {
                Assert.Equal(resource.Bytes,
                    File.ReadAllBytes(Path.Combine(output, $"resources/resource_{resource.ResourceId:D3}.bin")));
            }

            foreach (var image in root.GetProperty("images").EnumerateArray())
            {
                var parsed =
                    StandardImageFile.Parse(
                        File.ReadAllBytes(Path.Combine(output, image.GetProperty("file").GetString()!)));
                Assert.True(parsed.Success);
                var texture = Assert.Single(parsed.Textures);
                Assert.Equal(image.GetProperty("source").GetProperty("rgbaSha256").GetString(), Hash(texture.Pixels!));
                Assert.False(image.GetProperty("source").TryGetProperty("pixels", out _));
            }

            using var view = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "area_00/scene.json")));
            Assert.Equal(-777, view.RootElement.GetProperty("camera").GetProperty("x").GetInt32());
            Assert.True(view.RootElement.GetProperty("calls").GetArrayLength() > 0);
            Assert.Equal(8, Directory.GetFiles(Path.Combine(output, "area_00"), "*.png").Length);
            Assert.Equal(source.PackageSha256, Hash(File.ReadAllBytes(input)));
        });
    }

    [CorpusFact]
    public void TypedExportsCanOmitNativeViewsWhileRetainingGeneratedTerrain()
    {
        WithOriginal("5d86", (input, output) =>
        {
            Assert.Equal(0, PgSceneCommand.Execute(input, output, dataOnly: true));
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "scene-data.json")));
            Assert.True(manifest.RootElement.GetProperty("profile").GetProperty("cachePointChains").GetBoolean());
            Assert.Equal(9, manifest.RootElement.GetProperty("data").GetProperty("areas").GetArrayLength());
            Assert.Equal(0, manifest.RootElement.GetProperty("views").GetArrayLength());
            Assert.Empty(Directory.GetDirectories(output, "area_*"));
            var generated = manifest.RootElement.GetProperty("pointChainCaches").EnumerateArray()
                .SelectMany(chain => chain.GetProperty("segments").EnumerateArray())
                .Where(segment => segment.GetProperty("generated").GetBoolean()).ToArray();
            Assert.Equal(20, generated.Length);
            foreach (var image in generated)
            {
                var parsed =
                    StandardImageFile.Parse(
                        File.ReadAllBytes(Path.Combine(output, image.GetProperty("file").GetString()!)));
                Assert.True(parsed.Success);
                Assert.Equal(image.GetProperty("rgbaSha256").GetString(), Hash(Assert.Single(parsed.Textures).Pixels!));
            }
        });
    }

    [CorpusTheory]
    [InlineData("5d86", "cached-indexed-triangles", "cached-images", false, false)]
    [InlineData("983c", "direct-triangles", "com/nokia/mid/ui/DirectGraphics", false, false)]
    [InlineData("1abd", "direct-triangles", "javax/microedition/lcdui/Graphics", true, false)]
    [InlineData("a160", "cached-indexed-triangles", "cached-images", true, false)]
    [InlineData("0d80", "direct-triangles", "javax/microedition/lcdui/Graphics", false, true)]
    public void NativeExportsRetainAuditedHandsetRenderingBranches(string prefix, string chainMode, string api,
        bool clipX, bool repair)
    {
        WithOriginal(prefix, (input, output) =>
        {
            Assert.Equal(0, PgSceneCommand.Execute(input, output, 7, -777, -333));
            using var view = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "area_07/scene.json")));
            var profile = view.RootElement.GetProperty("profile");
            Assert.Equal(chainMode, profile.GetProperty("pointChainMode").GetString());
            Assert.Equal(api, profile.GetProperty("triangleApi").GetString());
            Assert.Equal(clipX, profile.GetProperty("clipColoredRectangleX").GetBoolean());
            Assert.Equal(repair, profile.GetProperty("repairColoredRectangles").GetBoolean());
            foreach (var call in view.RootElement.GetProperty("calls").EnumerateArray())
            {
                if (call.GetProperty("kind").GetString() == "fillTriangle")
                {
                    Assert.Equal(api, call.GetProperty("api").GetString());
                }
                else if (call.GetProperty("kind").GetString() == "drawImage")
                {
                    var source = call.GetProperty("source");
                    if (source.GetProperty("kind").GetString() == "chain")
                    {
                        Assert.True(source.GetProperty("segment").GetInt32() >= 0);
                    }
                }
            }

            var png = StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(output, "area_07/scene.png")));
            Assert.True(png.Success);
            Assert.Equal(profile.GetProperty("width").GetInt32(), Assert.Single(png.Textures).Width);
        });
    }

    [CorpusFact]
    public void RepackedKnownClassesRemainTypedOnlyBeforeAnyNativeOutput()
    {
        WithOriginal("06fc", (input, output) =>
        {
            using (var zip = ZipFile.Open(input, ZipArchiveMode.Update))
            using (var writer = new StreamWriter(zip.CreateEntry("catalog-note.txt").Open()))
            {
                writer.Write("Repacked test carrier");
            }

            var source = PgSceneSource.Read(input);
            Assert.False(source.IsKnownOriginalPackage);
            Assert.Throws<InvalidDataException>(() => PgSceneRenderer.Prepare(source, 0, new PgSceneCamera(0, 0)));
            Assert.Equal(1, PgSceneCommand.Execute(input, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(0, PgSceneCommand.Execute(input, output, dataOnly: true));
        });
    }

    [CorpusFact]
    public void LastAreaImageAndMetadataCollisionsProtectWholeBatchAndAdjacentOriginals()
    {
        WithOriginal("06fc", (input, output) =>
        {
            var adjacent = Path.Combine(Path.GetDirectoryName(input)!, "other-original.dat");
            var bytes = Enumerable.Range(0, 57).Select(i => (byte)(i * 3 + 1)).ToArray();
            File.WriteAllBytes(adjacent, bytes);
            foreach (var relative in ExpectedOutputPaths)
            {
                var selected = output + Guid.NewGuid().ToString("N");
                var collision = Path.Combine(selected, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(collision)!);
                File.WriteAllBytes(collision, bytes);
                Assert.Equal(1, PgSceneCommand.Execute(input, selected));
                Assert.Single(Directory.GetFiles(selected, "*", SearchOption.AllDirectories));
                Assert.Equal(bytes, File.ReadAllBytes(collision));
                Assert.Equal(bytes, File.ReadAllBytes(adjacent));
            }
        });
    }

    [CorpusFact]
    public void GeneratedTerrainDestinationParticipatesInWholeBatchPreflight()
    {
        WithOriginal("5d86", (input, output) =>
        {
            var image = PgScenePointChainCache.Generate(PgSceneSource.Read(input)).SelectMany(chain => chain.Segments)
                .Last(segment => segment.Generated);
            var collision = Path.Combine(output, image.File!);
            Directory.CreateDirectory(Path.GetDirectoryName(collision)!);
            File.Copy(input, collision);
            Assert.Equal(1, PgSceneCommand.Execute(input, output, dataOnly: true));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            Assert.Equal(File.ReadAllBytes(input), File.ReadAllBytes(collision));
        });
    }

    [CorpusFact]
    public void InvalidSelectionAndCancellationLeaveNoOutput()
    {
        WithOriginal("06fc", (input, output) =>
        {
            Assert.Equal(1, PgSceneCommand.Execute(input, output, 12));
            Assert.Equal(1, PgSceneCommand.Execute(input, output, cameraX: int.MinValue));
            Assert.Equal(1, PgSceneCommand.Execute(input, output, cameraY: 1, dataOnly: true));
            Assert.Equal(1, PgSceneCommand.Execute(input, output, token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    private void WithOriginal(string prefix, [JetBrains.Annotations.InstantHandle] Action<string, string> action)
    {
        Assert.SkipUnless(paths.HasSampleBuilds && paths.HasGoldenFiles, "Original PG corpus and references required.");
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "MobilePgSceneSources.json")));
        var row = golden.RootElement.GetProperty("variants").EnumerateArray().Single(item =>
            item.GetProperty("package").GetString()!.StartsWith(prefix, StringComparison.Ordinal));
        var package = row.GetProperty("package").GetString()!;
        var original = MobileCorpus.Package(paths.SampleBuildsDir, package,
            row.TryGetProperty("outputPath", out var legacyDirectory) ? legacyDirectory.GetString() : null);
        var temporary =
            Path.GetFullPath(Path.Combine(Path.GetTempPath(), "pg-command-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(temporary);
        try
        {
            var input = Path.Combine(temporary, "original.jar");
            File.Copy(original, input);
            action(input, Path.Combine(temporary, "export"));
            Assert.Equal(package, Hash(File.ReadAllBytes(original)));
        }
        finally
        {
            TestDirectoryCleanup.Delete(temporary, Path.GetTempPath(), "pg-command-");
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
