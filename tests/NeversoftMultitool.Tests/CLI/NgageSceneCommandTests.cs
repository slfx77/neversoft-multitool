using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.CLI;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NgageSceneCommandTests(TestPaths paths) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ngage-scene-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, true);
        }
    }

    [Fact]
    public void InvalidStateProfileAndCancellationCreateNoOutput()
    {
        var input = Path.Combine(_root, "input");
        Directory.CreateDirectory(input);
        var output = Path.Combine(_root, "output");
        Assert.Equal(1, NgageSceneCommand.Execute(input, output, players: 3, token: TestContext.Current.CancellationToken));
        Assert.Equal(1, NgageSceneCommand.Execute(input, output, token: TestContext.Current.CancellationToken));
        Assert.Equal(1, NgageSceneCommand.Execute(input, output, token: new CancellationToken(true)));
        Assert.False(Directory.Exists(output));
    }

    [CorpusFact]
    public void OriginalArchiveExportsExplicitVeniceBankAndReflectionFreeProvenance()
    {
        var input = NgageStartupFixture.PathToArchive(paths);
        var output = Path.Combine(_root, "output");
        Assert.Equal(0, NgageSceneCommand.Execute(input, output, "SkVen_2.psx"));
        var folder = Path.Combine(output, "SkVen_2");
        var glb = File.ReadAllBytes(Path.Combine(folder, "scene.glb"));
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "scene.json")));
        var result = json.RootElement;
        Assert.Equal("SkVen_O.psx", result.GetProperty("bank").GetString());
        Assert.Equal(1, result.GetProperty("players").GetInt32());
        Assert.False(result.GetProperty("usesAutoexec2").GetBoolean());
        Assert.True(result.GetProperty("bankObjects").GetArrayLength() > 0);
        Assert.True(result.GetProperty("authoredBankPlacements").GetArrayLength() > 0);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(glb)), result.GetProperty("glbSha256").GetString());
        Assert.Equal(result.GetProperty("triggerSha256").GetString(),
            Convert.ToHexStringLower(SHA256.HashData(result.GetProperty("originalTriggerBytes").GetBytesFromBase64())));
        Assert.Contains(result.GetProperty("sourceMembers").EnumerateArray(), member =>
            member.GetProperty("name").GetString()!.Equals("skven_o.PSX", StringComparison.OrdinalIgnoreCase));
        Assert.True(result.GetProperty("exportTriangles").GetInt32() > 0);
        var meshes = result.GetProperty("sceneMeshes").EnumerateArray().ToArray();
        Assert.NotEmpty(meshes);
        Assert.All(result.GetProperty("sceneNodes").EnumerateArray(), node =>
        {
            if (!node.TryGetProperty("meshIndex", out var index))
            {
                return;
            }

            Assert.InRange(index.GetInt32(), 0, meshes.Length - 1);
            Assert.Equal(index.GetInt32(), meshes[index.GetInt32()].GetProperty("index").GetInt32());
            Assert.Equal(3, meshes[index.GetInt32()].GetProperty("exportLocalSeparation").GetArrayLength());
        });
        using var stream = new MemoryStream(glb);
        var exported = ModelRoot.ReadGLB(stream);
        Assert.All(exported.LogicalMeshes, mesh => Assert.Contains(meshes,
            source => source.GetProperty("name").GetString() == mesh.Name));
    }

    [CorpusFact]
    public void AdjacentOriginalAliasAndMalformedLaterRootRejectTheWholeOutputPlan()
    {
        var archive = NgageStartupFixture.Open(paths);
        using var fs = archive.FileSystem;
        var input = Path.Combine(_root, "input");
        Directory.CreateDirectory(input);
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "NgageStartup.json")));
        var geometryNames = golden.RootElement.GetProperty("roots").EnumerateArray()
            .Select(root => root.GetProperty("geometry").GetString()!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            if (!entry.Name.EndsWith(".psx", StringComparison.OrdinalIgnoreCase) &&
                !entry.Name.EndsWith(".trg", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (geometryNames.Contains(entry.Name) && !entry.Name.Equals("SkVans.psx",
                                                       StringComparison.OrdinalIgnoreCase)
                                                   && !entry.Name.Equals("SkWare.psx",
                                                       StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            File.WriteAllBytes(Path.Combine(input, entry.Name), archive.ReadEntryBytes(entry));
        }

        var original = Path.Combine(input, "SkVans", "scene.glb");
        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
        File.WriteAllText(original, "original adjacent source");
        Assert.Equal(1, NgageSceneCommand.Execute(input, input, "SkVans.psx"));
        Assert.Equal("original adjacent source", File.ReadAllText(original));
        Assert.False(File.Exists(Path.Combine(input, "SkVans", "scene.json")));
        File.WriteAllBytes(Path.Combine(input, "SkWare.psx"), [0]);
        var output = Path.Combine(_root, "output");
        Assert.Equal(1, NgageSceneCommand.Execute(input, output));
        Assert.False(Directory.Exists(output));
    }
}