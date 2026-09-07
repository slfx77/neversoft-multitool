using System.Buffers.Binary;
using System.Security.Cryptography;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;
using NeversoftMultitool.Core.Formats.Texture.NextGen;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class ThawXenSkinTextureOwnerTests(TestPaths paths)
{
    private const string ThawX360 =
        "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";
    private const uint SyntheticChecksum = 0x12345678;

    [Theory]
    [InlineData("ped.skin.xen", "ped.tex.xen")]
    [InlineData("ped.skin.skin.xen", "ped.tex.stex.xen")]
    [InlineData(@"models\peds\PED.SKIN.XEN", "PED.tex.xen")]
    [InlineData("models/peds/PED.SKIN.SKIN.XEN", "PED.tex.stex.xen")]
    public void CompanionName_UsesTheExactAuditedSuffixTransform(
        string skinName,
        string expected)
    {
        Assert.True(MeshCompanionResolver.TryGetThawXenSkinTextureCompanionName(
            skinName, out var actual));
        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData("ped.skin.ps3")]
    [InlineData("ped.mdl.xen")]
    [InlineData("ped.skin")]
    [InlineData(".skin.xen")]
    [InlineData(".skin.skin.xen")]
    public void CompanionName_RejectsNonOwnersAndEmptyStems(string skinName)
    {
        Assert.False(MeshCompanionResolver.TryGetThawXenSkinTextureCompanionName(
            skinName, out var companion));
        Assert.Empty(companion);
    }

    [Fact]
    public void LooseFilesystemOwner_IgnoresWrongSuffixAndSubdirectoryThenCachesExactPng()
    {
        using var temp = new TempDirectory();
        var skinPath = Path.Combine(temp.Path, "hero.skin.xen");
        WriteFile(skinPath, [0x01]);
        WriteFile(Path.Combine(temp.Path, "hero.tex.stex.xen"),
            BuildSingleXenonArgbDictionary());
        WriteFile(Path.Combine(temp.Path, "Textures", "hero.tex.xen"),
            BuildSingleXenonArgbDictionary());
        var source = new FileSystemAssetSource(skinPath);

        Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName));

        WriteFile(Path.Combine(temp.Path, "hero.tex.xen"),
            BuildSingleXenonArgbDictionary());
        var provider = MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName);
        Assert.NotNull(provider);

        var png = provider!(SyntheticChecksum);
        Assert.NotNull(png);
        Assert.Same(png, provider(SyntheticChecksum));
        Assert.Null(provider(0xDEADBEEF));
    }

    [Fact]
    public void PackagedFilesystemOwner_RequiresTexStexAndMatchingSelectedSkin()
    {
        using var temp = new TempDirectory();
        var skinPath = Path.Combine(temp.Path, "hero.skin.skin.xen");
        WriteFile(skinPath, [0x01]);
        WriteFile(Path.Combine(temp.Path, "hero.tex.xen"),
            BuildSingleXenonArgbDictionary());
        var source = new FileSystemAssetSource(skinPath);

        Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName));

        WriteFile(Path.Combine(temp.Path, "hero.tex.stex.xen"),
            BuildSingleXenonArgbDictionary());
        Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, "different.skin.skin.xen"));
        var provider = MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName);
        Assert.NotNull(provider);
        Assert.NotNull(provider!(SyntheticChecksum));
    }

    [Fact]
    public void OwnerProviders_KeepCollidingChecksumsScopedToTheirOwnDictionary()
    {
        using var temp = new TempDirectory();
        var firstSkin = Path.Combine(temp.Path, "first", "hero.skin.xen");
        var secondSkin = Path.Combine(temp.Path, "second", "hero.skin.xen");
        WriteFile(firstSkin, [0x01]);
        WriteFile(secondSkin, [0x01]);
        WriteFile(Path.Combine(Path.GetDirectoryName(firstSkin)!, "hero.tex.xen"),
            BuildSingleXenonArgbDictionary(red: 10));
        WriteFile(Path.Combine(Path.GetDirectoryName(secondSkin)!, "hero.tex.xen"),
            BuildSingleXenonArgbDictionary(red: 90));

        var first = MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            new FileSystemAssetSource(firstSkin), Path.GetFileName(firstSkin));
        var second = MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            new FileSystemAssetSource(secondSkin), Path.GetFileName(secondSkin));
        Assert.NotNull(first);
        Assert.NotNull(second);

        var firstPng = first!(SyntheticChecksum);
        var secondPng = second!(SyntheticChecksum);
        Assert.NotNull(firstPng);
        Assert.NotNull(secondPng);
        Assert.False(firstPng.AsSpan().SequenceEqual(secondPng));
        Assert.Same(firstPng, first(SyntheticChecksum));
        Assert.Same(secondPng, second(SyntheticChecksum));
    }

    [Fact]
    public void ExactOwner_MissingMalformedOrPs3DictionaryFailsClosed()
    {
        using var temp = new TempDirectory();
        var skinPath = Path.Combine(temp.Path, "hero.skin.xen");
        var texturePath = Path.Combine(temp.Path, "hero.tex.xen");
        WriteFile(skinPath, [0x01]);
        var source = new FileSystemAssetSource(skinPath);

        Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName));

        WriteFile(texturePath, [0xFA, 0xCE, 0xCA, 0xA7]);
        Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName));

        WriteFile(texturePath, BuildSinglePs3ArgbDictionary());
        Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName));
    }

    [Fact]
    public void ExactOwner_DuplicateTextureChecksumsFailClosed()
    {
        using var temp = new TempDirectory();
        var skinPath = Path.Combine(temp.Path, "hero.skin.xen");
        var texturePath = Path.Combine(temp.Path, "hero.tex.xen");
        WriteFile(skinPath, [0x01]);
        var dictionary = BuildDuplicateChecksumXenonArgbDictionary();
        Assert.True(NextGenTexFile.TryProbe(dictionary, out var isPs3, out _));
        Assert.False(isPs3);
        var parsed = NextGenTexFile.Parse(dictionary);
        Assert.True(parsed.Success, parsed.ErrorMessage);
        Assert.Equal(2, parsed.Textures.Count);
        Assert.All(parsed.Textures, static texture => Assert.NotNull(texture.Pixels));
        Assert.Single(parsed.Textures.Select(static texture => texture.Checksum).Distinct());

        WriteFile(texturePath, dictionary);
        var source = new FileSystemAssetSource(skinPath);
        Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName));
    }

    [Fact]
    public void ArchiveOwner_DoesNotUseUniqueRemoteDirectoryFallback()
    {
        var (wadPath, tempDirectory) =
            global::NeversoftMultitool.Tests.Core.Formats.ArchiveAssetSourceTests
                .BuildWadOnDisk(
                    ("models/selected/hero.skin.skin.xen", new byte[] { 0x01 }),
                    ("models/remote/hero.tex.stex.xen",
                        BuildSingleXenonArgbDictionary()));
        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var entry = backend!.FindByPath("models/selected/hero.skin.skin.xen");
            Assert.NotNull(entry);
            var source = new ArchiveAssetSource(backend, entry!);

            // ArchiveAssetSource's general companion API would accept the unique
            // remote basename. The strict THAW owner route must not.
            Assert.NotNull(source.TryReadCompanion("hero.tex.stex.xen"));
            Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
                source, source.EntryName));
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void ArchiveOwner_BindsExactSameDirectoryPackagedCompanion()
    {
        var (wadPath, tempDirectory) =
            global::NeversoftMultitool.Tests.Core.Formats.ArchiveAssetSourceTests
                .BuildWadOnDisk(
                    ("models/selected/hero.skin.skin.xen", new byte[] { 0x01 }),
                    ("models/selected/hero.tex.stex.xen",
                        BuildSingleXenonArgbDictionary()));
        ArchiveAssetBackend? backend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var entry = backend!.FindByPath("models/selected/hero.skin.skin.xen");
            Assert.NotNull(entry);
            var source = new ArchiveAssetSource(backend, entry!);

            var provider = MeshCompanionResolver.BuildThawXenSkinTextureProvider(
                source, source.EntryName);
            Assert.NotNull(provider);
            Assert.NotNull(provider!(SyntheticChecksum));
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [Fact]
    public void ArchiveOwner_OutOfRangeSameDirectoryCompanionFailsClosed()
    {
        var (wadPath, tempDirectory) =
            global::NeversoftMultitool.Tests.Core.Formats.ArchiveAssetSourceTests
                .BuildWadOnDisk(
                    ("models/selected/hero.skin.skin.xen", new byte[] { 0x01 }),
                    ("models/selected/hero.tex.stex.xen",
                        BuildSingleXenonArgbDictionary()));
        ArchiveAssetBackend? backend = null;
        try
        {
            // Keep the HED declarations but truncate the WAD before opening it.
            // The exact companion lookup reaches an invalid archive range and
            // optional texture enrichment must leave the skin untextured.
            WriteFile(wadPath, [0x01]);
            backend = ArchiveAssetBackend.TryOpen(wadPath);
            Assert.NotNull(backend);
            var entry = backend!.FindByPath("models/selected/hero.skin.skin.xen");
            Assert.NotNull(entry);
            var source = new ArchiveAssetSource(backend, entry!);

            Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
                source, source.EntryName));
        }
        finally
        {
            backend?.FileSystem.Dispose();
            Directory.Delete(tempDirectory, recursive: true);
        }
    }

    [CorpusFact]
    public void DirectPedBallerOwner_BindsAllTwelveRefsAndParserPublishesFourBaseTextures()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var skinPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360,
            "data", "models", "peds", "ped_baller", "ped_baller.skin.xen");
        var texturePath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360,
            "data", "models", "peds", "ped_baller", "ped_baller.tex.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(texturePath),
            "THAW Xbox 360 direct ped_baller skin/TEX fixtures are unavailable");

        Assert.Equal(80_976, new FileInfo(skinPath).Length);
        Assert.Equal(774_144, new FileInfo(texturePath).Length);
        Assert.Equal(
            "C2B39EE802A9BCD8F331758B7CCC46BC84167D33D3A1EF5951A16BF2E51CD9D5",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(skinPath))));
        Assert.Equal(
            "F54D607BFE49BDB1E46C341EDC436F2D93B6056021A02BAEDDA25B55F4BBA80F",
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(texturePath))));

        var source = new FileSystemAssetSource(skinPath);
        var provider = MeshCompanionResolver.BuildThawXenSkinTextureProvider(
            source, source.EntryName);
        Assert.NotNull(provider);
        uint[] allMaterialRefs =
        [
            0x0370115B, 0x86840F80, 0x1EF45CB3,
            0x658BD6AF, 0xF3541AD1, 0x6B2449E2,
            0x441C1526, 0x1B788B4E, 0x8308D87D,
            0x35862910, 0xBD0B1726, 0x257B4415
        ];
        Assert.All(allMaterialRefs, checksum => Assert.NotNull(provider!(checksum)));
        Assert.Null(provider!(0xDEADBEEF));

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "ped_baller",
            SourceKind = ModelSourceKind.XbxScene,
            // The exact owner must win even when the caller supplies an
            // unrelated explicit path (the skin itself is not a TEX).
            TexturePath = skinPath
        });
        Assert.Equal(4, document.Materials.Count);
        Assert.All(document.Materials, static material =>
        {
            Assert.NotNull(material.TextureIndex);
            Assert.Single(material.NativeMetadata.OfType<ThawXenV3MaterialRenderMetadata>());
            Assert.Empty(material.NativeMetadata.OfType<XbxMaterialRenderMetadata>());
        });
        Assert.Equal(
            new uint[] { 0x0370115B, 0x35862910, 0x441C1526, 0x658BD6AF },
            document.Textures
                .Select(static texture => texture.NativeChecksum!.Value)
                .Order()
                .ToArray());
    }

    [CorpusFact]
    public void PackagedPigeonOwner_ParserPublishesItsExactBaseTexture()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var skinPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360,
            "Compressed", "Worlds", "worldZones", "z_sv2", "z_sv2ped.pak",
            "models", "animals", "anl_pigeon", "anl_pigeon.skin.skin.xen");
        var texturePath = Path.Combine(
            Path.GetDirectoryName(skinPath)!, "anl_pigeon.tex.stex.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(texturePath),
            "THAW Xbox 360 packaged pigeon skin/TEX fixtures are unavailable");

        var source = new FileSystemAssetSource(skinPath);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "anl_pigeon",
            SourceKind = ModelSourceKind.XbxScene
        });

        Assert.Single(document.Materials.Where(static material => material.TextureIndex != null));
        var texture = Assert.Single(document.Textures);
        Assert.Equal(0x8FB63BC0u, texture.NativeChecksum);
    }

    [CorpusFact]
    public void WholeCorpus_PinsEveryExactOwnerAndLeavesOnlyTheThirtySixOwnerlessSkins()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var skins = paths.FindSampleFiles(ThawX360, "*.skin.xen")
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(2_386, skins.Length);

        var looseOwners = 0;
        var packagedOwners = 0;
        var ownerless = 0;
        long dictionaryRecords = 0;
        long resolvedReferences = 0;
        long ownerlessReferences = 0;
        var unrelatedTexturePath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360,
            "data", "models", "peds", "ped_baller", "ped_baller.tex.xen");
        Assert.True(File.Exists(unrelatedTexturePath));

        foreach (var skinPath in skins)
        {
            var skinName = Path.GetFileName(skinPath);
            Assert.True(MeshCompanionResolver.TryGetThawXenSkinTextureCompanionName(
                skinName, out var companionName));

            var scene = NextGenSceneFile.ParseThawXenSkin(
                skinName, File.ReadAllBytes(skinPath));
            var references = scene.Materials
                .SelectMany(static material => material.ThawXenV3!.SourcePasses)
                .Select(static pass => pass.TextureChecksum)
                .Where(static checksum => checksum != 0)
                .ToArray();

            var source = new FileSystemAssetSource(skinPath);
            var dictionary = source.TryReadCompanion(companionName);
            if (dictionary == null)
            {
                ownerless++;
                ownerlessReferences += references.Length;
                Assert.Null(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
                    source, skinName));
                var document = new MeshModelParser().Parse(new MeshImportRequest
                {
                    Source = source,
                    FileName = skinName,
                    OutputStem = Path.GetFileNameWithoutExtension(skinName),
                    SourceKind = ModelSourceKind.XbxScene,
                    TexturePath = unrelatedTexturePath
                });
                Assert.Empty(document.Textures);
                Assert.All(document.Materials,
                    static material => Assert.Null(material.TextureIndex));
                continue;
            }

            if (skinName.EndsWith(".skin.skin.xen", StringComparison.OrdinalIgnoreCase))
                packagedOwners++;
            else
                looseOwners++;

            Assert.True(NextGenTexFile.TryProbe(dictionary, out var isPs3, out var error),
                $"{skinPath}: {error}");
            Assert.False(isPs3, skinPath);
            var parsed = NextGenTexFile.Parse(dictionary);
            Assert.True(parsed.Success, $"{skinPath}: {parsed.ErrorMessage}");
            var checksums = parsed.Textures
                .Select(static texture => texture.Checksum)
                .ToHashSet();
            Assert.Equal(parsed.Textures.Count, checksums.Count);
            Assert.All(parsed.Textures, static texture => Assert.NotNull(texture.Pixels));
            Assert.All(references, checksum => Assert.Contains(checksum, checksums));
            Assert.NotNull(MeshCompanionResolver.BuildThawXenSkinTextureProvider(
                source, skinName));

            dictionaryRecords += parsed.Textures.Count;
            resolvedReferences += references.Length;
        }

        Assert.Equal(334, looseOwners);
        Assert.Equal(2_016, packagedOwners);
        Assert.Equal(36, ownerless);
        Assert.Equal(12_914, dictionaryRecords);
        Assert.Equal(18_259, resolvedReferences);
        Assert.Equal(89, ownerlessReferences);
    }

    private static byte[] BuildSingleXenonArgbDictionary(byte red = 10)
    {
        const int tableOffset = 0x20;
        const int recordSize = 32;
        const int auxStride = 40;
        const int dataStart = tableOffset + recordSize + auxStride;
        const int payloadOffset = 4096;
        const int allocationSize = 4096;
        const int surfaceOffset = XenosTiling.SubTileBlockOffset * 4;
        var data = new byte[payloadOffset + allocationSize];

        BinaryPrimitives.WriteUInt32BigEndian(data, 0xFACECAA7);
        data[4] = 1;
        data[5] = 0x1C;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), tableOffset);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x0C), dataStart);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x10), uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x18), 0x1C);
        data.AsSpan(0x1C, tableOffset - 0x1C).Fill(0xEF);

        data[tableOffset] = recordSize / 4;
        data[tableOffset + 1] = recordSize;
        data[tableOffset + 3] = 6;
        BinaryPrimitives.WriteUInt32BigEndian(
            data.AsSpan(tableOffset + 4), SyntheticChecksum);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(tableOffset + 8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(tableOffset + 10), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(tableOffset + 28), payloadOffset);

        var auxOffset = tableOffset + recordSize;
        BinaryPrimitives.WriteUInt32BigEndian(
            data.AsSpan(auxOffset + auxStride - 20),
            6u | 2u << 6);
        data[payloadOffset + surfaceOffset] = 30;
        data[payloadOffset + surfaceOffset + 1] = 20;
        data[payloadOffset + surfaceOffset + 2] = red;
        data[payloadOffset + surfaceOffset + 3] = 255;
        return data;
    }

    private static byte[] BuildSinglePs3ArgbDictionary()
    {
        const int tableOffset = 0x28;
        const int recordSize = 48;
        const int auxOffset = tableOffset + recordSize;
        const int dataStart = auxOffset + 24;
        var data = new byte[dataStart];

        BinaryPrimitives.WriteUInt32BigEndian(data, 0xFACECAA7);
        data[4] = 2;
        data[5] = 0x24;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), tableOffset);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x0C), dataStart);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x10), uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x18), 0x24);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x1C), (uint)data.Length);
        data.AsSpan(0x24, tableOffset - 0x24).Fill(0xEF);

        data[tableOffset] = recordSize / 4;
        data[tableOffset + 1] = recordSize;
        data[tableOffset + 3] = 0x85;
        BinaryPrimitives.WriteUInt32BigEndian(
            data.AsSpan(tableOffset + 4), SyntheticChecksum);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(tableOffset + 8), 1);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(tableOffset + 10), 1);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(tableOffset + 32), 4);
        data[auxOffset] = 0x85;
        return data;
    }

    private static byte[] BuildDuplicateChecksumXenonArgbDictionary()
    {
        const int tableOffset = 0x20;
        const int recordSize = 32;
        const int auxStride = 40;
        const int textureCount = 2;
        const int dataStart = tableOffset + textureCount * recordSize + textureCount * auxStride;
        const int allocationSize = 4096;
        const int surfaceOffset = XenosTiling.SubTileBlockOffset * 4;
        var data = new byte[0x3000];

        BinaryPrimitives.WriteUInt32BigEndian(data, 0xFACECAA7);
        data[4] = 1;
        data[5] = 0x1C;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), textureCount);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), tableOffset);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x0C), dataStart);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x10), uint.MaxValue);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(0x18), 0x1C);
        data.AsSpan(0x1C, tableOffset - 0x1C).Fill(0xEF);

        for (var index = 0; index < textureCount; index++)
        {
            var recordOffset = tableOffset + index * recordSize;
            var auxOffset = tableOffset + textureCount * recordSize + index * auxStride;
            var payloadOffset = (index + 1) * allocationSize;
            data[recordOffset] = recordSize / 4;
            data[recordOffset + 1] = recordSize;
            data[recordOffset + 3] = 6;
            BinaryPrimitives.WriteUInt32BigEndian(
                data.AsSpan(recordOffset + 4), SyntheticChecksum);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(recordOffset + 8), 1);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(recordOffset + 10), 1);
            BinaryPrimitives.WriteUInt32BigEndian(
                data.AsSpan(recordOffset + 28), (uint)payloadOffset);
            BinaryPrimitives.WriteUInt32BigEndian(
                data.AsSpan(auxOffset + auxStride - 20),
                6u | 2u << 6);
            data[payloadOffset + surfaceOffset] = (byte)(30 + index);
            data[payloadOffset + surfaceOffset + 1] = 20;
            data[payloadOffset + surfaceOffset + 2] = 10;
            data[payloadOffset + surfaceOffset + 3] = 255;
        }

        return data;
    }

    private static void WriteFile(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "nmt-thaw-xen-tex-owner-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, recursive: true);
            }
            catch
            {
                // Test cleanup is best-effort.
            }
        }
    }
}
