using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats.Texture;
using NeversoftMultitool.Tests.Core.Formats.Mobile;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps4J2MeSceneCommandTests(TestPaths paths)
{
    [Fact]
    public void UnknownCodeRevisionAndCancellationCreateNoArtifacts()
    {
        InDirectory(root =>
        {
            var source = Path.Combine(root, "source");
            Directory.CreateDirectory(source);
            File.WriteAllBytes(Path.Combine(source, "c.class"), [0xCA, 0xFE, 0xBA, 0xBE]);
            var output = Path.Combine(root, "export");
            Assert.Equal(1, Thps4J2MeSceneCommand.Execute(source, output));
            Assert.False(Directory.Exists(output));
            Assert.Equal(1, Thps4J2MeSceneCommand.Execute(source, output, token: new CancellationToken(true)));
            Assert.False(Directory.Exists(output));
        });
    }

    [CorpusFact]
    public void JarAndExtractedMembersProduceIdenticalScenesAndInventory()
    {
        var corpus = Thps4J2MeSceneTests.CorpusDirectory(paths);
        InDirectory(root =>
        {
            var source = CopySource(corpus, root);
            // The game looks up the root sprite. A nested file with the same basename
            // still belongs in the inventory but must never become the rider texture.
            var nested = Directory.CreateDirectory(Path.Combine(source, "other"));
            File.WriteAllBytes(Path.Combine(nested.FullName, "tr.png"), [1, 2, 3]);
            var jar = Path.Combine(root, "game.jar");
            ZipFile.CreateFromDirectory(source, jar);
            var extracted = Path.Combine(root, "from-folder");
            var packed = Path.Combine(root, "from-jar");
            Assert.Equal(0, Thps4J2MeSceneCommand.Execute(source, extracted));
            Assert.Equal(0, Thps4J2MeSceneCommand.Execute(jar, packed));
            foreach (var file in Directory.EnumerateFiles(extracted, "*", SearchOption.AllDirectories))
            {
                var actual = Path.Combine(packed, Path.GetRelativePath(extracted, file));
                Assert.Equal(File.ReadAllBytes(file), File.ReadAllBytes(actual));
            }
        });
    }

    [CorpusFact]
    public void DefaultExportHasSixVerifiedLayersExactProvenanceAndSeparateHudLayout()
    {
        var corpus = Thps4J2MeSceneTests.CorpusDirectory(paths);
        InDirectory(root =>
        {
            var source = CopySource(corpus, root);
            var before = Directory.GetFiles(source, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllBytes);
            var output = Path.Combine(root, "export");
            Assert.Equal(0, Thps4J2MeSceneCommand.Execute(source, output));
            Assert.Equal(6, Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Length);
            using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(output, "scene.json")));
            var manifest = json.RootElement;
            Assert.Equal(10, manifest.GetProperty("drawSlots").GetArrayLength());
            Assert.Equal("!THPS4.B", manifest.GetProperty("drawSlots")[7].GetProperty("initialVisibility").GetString());
            Assert.Equal(15, manifest.GetProperty("verifiedInputs").GetArrayLength());
            Assert.Equal(before.Count, manifest.GetProperty("sourceInventory").GetArrayLength());
            foreach (var item in manifest.GetProperty("sourceInventory").EnumerateArray())
            {
                Assert.Equal(Hash(File.ReadAllBytes(Path.Combine(source, item.GetProperty("name").GetString()!))),
                    item.GetProperty("sha256").GetString());
            }

            Assert.Contains("not a fixed animation FPS", manifest.GetProperty("timing").GetString());
            foreach (var scene in manifest.GetProperty("scenes").EnumerateArray())
            {
                Assert.Equal([47, 94],
                    scene.GetProperty("drawPosition").EnumerateArray().Select(value => value.GetInt32()));
                Assert.Equal(7, scene.GetProperty("sprite").GetInt32());
                foreach (var layer in scene.GetProperty("layers").EnumerateArray())
                {
                    var decoded =
                        StandardImageFile.Parse(
                            File.ReadAllBytes(Path.Combine(output, layer.GetProperty("output").GetString()!)));
                    Assert.True(decoded.Success, decoded.ErrorMessage);
                    Assert.Equal(layer.GetProperty("rgbaSha256").GetString(), Hash(decoded.Textures[0].Pixels!));
                }
            }

            foreach (var (path, bytes) in before)
            {
                Assert.Equal(bytes, File.ReadAllBytes(path));
            }
        });
    }

    [CorpusFact]
    public void LaterInvalidBackgroundAndUnusedDamagedSourceAliasArePreflighted()
    {
        var corpus = Thps4J2MeSceneTests.CorpusDirectory(paths);
        InDirectory(root =>
        {
            var source = CopySource(corpus, root);
            var output = Path.Combine(root, "export");
            var background = Path.Combine(source, "cal.png");
            var original = File.ReadAllBytes(background);
            File.WriteAllBytes(background, ImageWriter.WritePngToMemory(1, 1, [1, 2, 3, 255]));
            Assert.Equal(1, Thps4J2MeSceneCommand.Execute(source, output));
            Assert.False(Directory.Exists(output));
            File.WriteAllBytes(background, original);
            var collision = Path.Combine(output, "cal", "scene.png");
            Directory.CreateDirectory(Path.GetDirectoryName(collision)!);
            var damaged = File.ReadAllBytes(Path.Combine(source, "ss2l.box"));
            File.WriteAllBytes(collision, damaged);
            Assert.Equal(1, Thps4J2MeSceneCommand.Execute(source, output));
            Assert.False(Directory.Exists(Path.Combine(output, "alc")));
            Assert.Equal(damaged, File.ReadAllBytes(collision));
            Assert.Single(Directory.GetFiles(output, "*", SearchOption.AllDirectories));
            File.WriteAllText(Path.Combine(source, "scene.json"), "protected adjacent original");
            Assert.Equal(1, Thps4J2MeSceneCommand.Execute(source, source));
            Assert.False(Directory.Exists(Path.Combine(source, "alc")));
            Assert.Equal("protected adjacent original", File.ReadAllText(Path.Combine(source, "scene.json")));
        });
    }

    [CorpusFact]
    public void ExplicitSceneFacingAndStepUseTheRequestedAuthoredPose()
    {
        var corpus = Thps4J2MeSceneTests.CorpusDirectory(paths);
        InDirectory(root =>
        {
            var output = Path.Combine(root, "export");
            Assert.Equal(0, Thps4J2MeSceneCommand.Execute(corpus, output, 1, 0));
            Assert.Equal(3, Directory.GetFiles(output, "*.png", SearchOption.AllDirectories).Length);
            Assert.False(Directory.Exists(Path.Combine(output, "alc")));
            var decoded = StandardImageFile.Parse(File.ReadAllBytes(Path.Combine(output, "cal", "scene.png")));
            Assert.Equal("60802430329cf57d7fb5d9e6161037721466109bfdf740a6fc60010652ee96a1",
                Hash(decoded.Textures[0].Pixels!));
            Assert.Equal(1, Thps4J2MeSceneCommand.Execute(corpus, Path.Combine(root, "bad"), facing: 2));
            Assert.False(Directory.Exists(Path.Combine(root, "bad")));
        });
    }

    private static string CopySource(string corpus, string root)
    {
        var source = Path.Combine(root, "source");
        foreach (var path in Directory.GetFiles(corpus, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(source, Path.GetRelativePath(corpus, path));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(path, target);
        }

        return source;
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static void InDirectory([JetBrains.Annotations.InstantHandle] Action<string> action)
    {
        var root = Path.Combine(Path.GetTempPath(), "nmt-thps4-scene-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            action(root);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }
}
