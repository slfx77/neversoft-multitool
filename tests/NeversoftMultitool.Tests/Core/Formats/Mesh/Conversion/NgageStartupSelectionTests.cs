using System.Security.Cryptography;
using System.Text.Json;
using NeversoftMultitool.Core.BinaryIO;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Texture.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class NgageStartupSelectionTests(TestPaths paths)
{
    [Fact]
    public void ExplicitSelectionRejectsInvalidStateAndUnknownRevisionWithoutReadingTheLevel()
    {
        var source = new RejectingSource();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NgageStartupScene.Resolve(source, "SkVen_2.psx", new NgageStartupSelection(3, 0), TestContext.Current.CancellationToken));
        Assert.Equal(0, source.Reads);
        Assert.Throws<InvalidDataException>(() =>
            NgageStartupScene.Resolve(source, "SkVen_2.psx", new NgageStartupSelection(1, 0), TestContext.Current.CancellationToken));
        Assert.Equal(1, source.Reads);
        Assert.Throws<OperationCanceledException>(() =>
            NgageStartupScene.Resolve(source, "SkVen_2.psx", new NgageStartupSelection(1, 0),
                new CancellationToken(true)));
        Assert.Equal(1, source.Reads);
        Assert.Throws<ArgumentException>(() => new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = "SkVen_2.psx",
            OutputStem = "test",
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = false,
            NgageStartupSelection = new NgageStartupSelection(1, 0)
        }));
    }

    [CorpusFact]
    public void All66SelectionsMatchIndependentBootOrderHashesAndEveryRawBankObject()
    {
        var archive = NgageStartupFixture.Open(paths);
        using var fs = archive.FileSystem;
        using var golden =
            JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.GoldenFilesDir!, "NgageStartup.json")));
        var count = 0;
        foreach (var root in golden.RootElement.GetProperty("roots").EnumerateArray())
        {
            var name = root.GetProperty("geometry").GetString()!;
            var source = NgageStartupFixture.Source(archive, name);
            Assert.Equal(root.GetProperty("geometrySha256").GetString(), Hash(source.ReadBytes()));
            foreach (var expected in root.GetProperty("states").EnumerateArray())
            {
                var state = new NgageStartupSelection(expected.GetProperty("players").GetInt32(),
                    expected.GetProperty("nativeMode").GetInt32());
                var actual = NgageStartupScene.Resolve(source, name, state);
                Assert.Equal(root.GetProperty("triggerSha256").GetString(), actual.TriggerSha256);
                Assert.Equal(expected.GetProperty("usesAutoexec2").GetBoolean(), actual.UsesAutoexec2);
                Assert.Equal(expected.GetProperty("bootNodeIndices").EnumerateArray().Select(v => v.GetInt32()),
                    actual.BootNodeIndices);
                Assert.Equal(expected.GetProperty("bank").GetString(), actual.BankName);
                Assert.Equal(expected.GetProperty("bankSha256").GetString(), actual.BankSha256);
                var objects = expected.GetProperty("bankObjects").EnumerateArray().ToArray();
                Assert.Equal(objects.Length, actual.Bank?.Objects.Count ?? 0);
                for (var i = 0; i < objects.Length; i++)
                {
                    var obj = actual.Bank!.Objects[i];
                    var reference = objects[i];
                    Assert.Equal(reference.GetProperty("flags").GetUInt32(), obj.Flags);
                    Assert.Equal(reference.GetProperty("positionRaw").EnumerateArray().Select(v => v.GetInt32()),
                        [obj.RawX, obj.RawY, obj.RawZ]);
                    Assert.Equal(reference.GetProperty("meshIndex").GetInt32(), obj.MeshIndex);
                    Assert.Equal(reference.GetProperty("modelChecksum").GetUInt32(),
                        actual.Bank.MeshNameHashes[obj.MeshIndex]);
                }

                count++;
            }
        }

        Assert.Equal(66, count);
    }

    [CorpusFact]
    public void VeniceExplicitStateRestoresItsAuthoredSinglePlayerBankAndLeavesOrdinaryDefaultsUnchanged()
    {
        var archive = NgageStartupFixture.Open(paths);
        using var fs = archive.FileSystem;
        var source = NgageStartupFixture.Source(archive, "SkVen_2.psx");
        var ordinary = Parse(null);
        var one = Parse(new NgageStartupSelection(1, 0));
        var two = Parse(new NgageStartupSelection(2, 0));
        var exception = Parse(new NgageStartupSelection(2, 10));
        Assert.Equal(ordinary.TriangleCount, two.TriangleCount);
        Assert.Equal(ordinary.Nodes.Select(node => (node.Name, node.Transform)),
            two.Nodes.Select(node => (node.Name, node.Transform)));
        Assert.Equal(one.TriangleCount, exception.TriangleCount);
        Assert.Equal(one.Nodes.Select(node => (node.Name, node.Transform)),
            exception.Nodes.Select(node => (node.Name, node.Transform)));
        Assert.True(one.TriangleCount > two.TriangleCount);
        Assert.DoesNotContain(two.Nodes, node => node.Name.StartsWith("objects_", StringComparison.Ordinal));
        Assert.Contains(one.Nodes, node => node.Name.StartsWith("objects_", StringComparison.Ordinal));
        Assert.All([ordinary, one, two, exception], document => Assert.Empty(document.Meshes
            .SelectMany(mesh => mesh.Primitives)
            .SelectMany(primitive => primitive.NativeMetadata).OfType<PsxSkyRenderMetadata>()));
        Assert.Equal(ordinary.NativeMetadata.OfType<PsxSkyBackdropMetadata>().SingleOrDefault()?.SkyColor,
            one.NativeMetadata.OfType<PsxSkyBackdropMetadata>().SingleOrDefault()?.SkyColor);

        ModelDocument Parse(NgageStartupSelection? state)
        {
            return new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = source,
                FileName = "SkVen_2.psx",
                OutputStem = "venice",
                SourceKind = ModelSourceKind.Psx,
                IncludeLevelObjects = true,
                NgageStartupSelection = state
            });
        }
    }

    [CorpusFact]
    public void ChangedTriggerUnregisteredGeometryAndMissingSelectedBankNeverFallBack()
    {
        var archive = NgageStartupFixture.Open(paths);
        using var fs = archive.FileSystem;
        var source = NgageStartupFixture.Source(archive, "SkVen_2.psx");
        Assert.Throws<InvalidDataException>(() =>
            NgageStartupScene.Resolve(source, "SkVen.psx", new NgageStartupSelection(1, 0)));
        var changed = source.TryReadCompanion("SkVen_t.trg")!.ToArray();
        changed[changed.Length / 2] ^= 1;
        Assert.Throws<InvalidDataException>(() => NgageStartupScene.Resolve(new OverrideSource(source, changed, false),
            "SkVen_2.psx", new NgageStartupSelection(1, 0)));
        Assert.Throws<InvalidDataException>(() => NgageStartupScene.Resolve(new OverrideSource(source, null, true),
            "SkVen_2.psx", new NgageStartupSelection(1, 0)));
    }

    [CorpusFact]
    public void RoswellSqueezedBankResolvesItsThreeTexturesFromTheExactBootSpoolLibrary()
    {
        var archive = NgageStartupFixture.Open(paths);
        using var fs = archive.FileSystem;
        var source = NgageStartupFixture.Source(archive, "SkRos_2.psx");
        var resolution = NgageStartupScene.Resolve(source, "SkRos_2.psx", new NgageStartupSelection(2, 0));
        Assert.Equal("SkRosO2.psx", resolution.BankName);
        Assert.Contains("SkRos_L.psx", resolution.SpooledRegions);
        var bank = source.TryReadCompanion(resolution.BankName)!;
        var library = source.TryReadCompanion("SkRos_L.psx")!;
        var ordinary = MeshCompanionResolver.BuildPsxTextureProvider(source, resolution.BankName, bank);
        var selected =
            MeshCompanionResolver.BuildPsxTextureProvider(source, resolution.BankName, bank, resolution.SpooledRegions);
        var hashes = resolution.Bank!.Meshes.SelectMany(mesh => mesh.Faces).Where(face => face.IsTextured)
            .Select(face => face.TextureHash).Distinct().ToArray();
        var browserScene = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "roswell",
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = true,
            CancellationToken = TestContext.Current.CancellationToken
        });
        var boundBankTextures = browserScene.Nodes
            .Where(node => node.Name.StartsWith("objects_", StringComparison.Ordinal) && node.MeshIndex.HasValue)
            .SelectMany(node => browserScene.Meshes[node.MeshIndex!.Value].Primitives)
            .Where(primitive => primitive.MaterialIndex >= 0)
            .Select(primitive => browserScene.Materials[primitive.MaterialIndex].TextureIndex)
            .OfType<int>()
            .Distinct()
            .Select(index => browserScene.Textures[index])
            .ToArray();
        Assert.Equal(3, hashes.Length);
        foreach (var hash in hashes)
        {
            var expected =
                PsxLibrary.ExtractTextureByHash(library, hash, "SkRos_L.psx", preserveRuntimeSemiTransparency: true);
            Assert.NotNull(expected);
            var png = ImageWriter.WritePngToMemory(expected.Value.Width, expected.Value.Height, expected.Value.Rgba);
            Assert.Equal(png, selected(hash));
            // Without the startup state the provider reads the same boot script: SkRos_T's
            // AUTOEXEC2 loads SkRos_L ahead of SkRosO2, which no file-name rule derives.
            Assert.Equal(png, ordinary(hash));
            // The material writer converts the raw STP palette markers for each face.
            // Test the exact source bytes above and the bank primitive's binding here.
            Assert.Contains(boundBankTextures, texture => texture.NativeChecksum == hash && texture.PngBytes is { Length: > 0 });
        }
    }

    private static string Hash(byte[] bytes)
    {
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private sealed class RejectingSource : AssetSource
    {
        internal int Reads;
        public override string DisplayName => "unknown";
        public override string EntryName => "SkVen_2.psx";

        public override byte[] ReadBytes()
        {
            throw new InvalidOperationException("Level must not be read");
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            return true;
        }

        public override byte[] TryReadCompanion(string nameWithExtension)
        {
            Reads++;
            return "_TRG\u0002\0\0\0"u8.ToArray();
        }

        public override byte[] TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            return TryReadCompanion(stem);
        }
    }

    private sealed class OverrideSource(AssetSource source, byte[]? trigger, bool omitBank) : AssetSource
    {
        public override string DisplayName => source.DisplayName;
        public override string EntryName => source.EntryName;

        public override byte[] ReadBytes()
        {
            return source.ReadBytes();
        }

        public override bool CompanionExists(string nameWithExtension)
        {
            return TryReadCompanion(nameWithExtension) != null;
        }

        public override byte[]? TryReadCompanion(string nameWithExtension)
        {
            if (nameWithExtension.EndsWith(".trg", StringComparison.OrdinalIgnoreCase))
            {
                return trigger ?? source.TryReadCompanion(nameWithExtension);
            }

            return omitBank && nameWithExtension.Equals("SkVen_O.psx", StringComparison.OrdinalIgnoreCase)
                ? null
                : source.TryReadCompanion(nameWithExtension);
        }

        public override byte[]? TryReadCompanion(string stem, IReadOnlyList<string> extensions,
            IReadOnlyList<string>? subdirs = null)
        {
            foreach (var extension in extensions)
            {
                if (TryReadCompanion(stem + extension) is { } bytes)
                {
                    return bytes;
                }
            }

            return null;
        }
    }
}
