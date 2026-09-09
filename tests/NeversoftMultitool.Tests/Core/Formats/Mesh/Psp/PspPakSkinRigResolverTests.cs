using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Qb;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class PspPakSkinRigResolverTests(TestPaths paths)
{
    private const string FinalBuild = "Tony Hawk's Project 8 (2006-10-14, PSP - Final)";
    private const string Rev1Build = "Tony Hawk's Project 8 (2007-2-16, PSP - Rev1)";

    private const string DriverPackage =
        "cutscenes/cf_legarage/psp/cf_legarage_main/cf_legarage_main.pak.psp";

    private const string SchoolPackage = "worlds/worldzones/z_inschool/z_inschool.pak.psp";
    private const string DriverBModel = @"Models\peds\Ped_ForkLiftDriver\Ped_ForkLiftDriverB.skin";
    private const string DriverAModel = @"Models\peds\Ped_ForkLiftDriver\Ped_ForkliftDriverA.skin";
    private const string BannerModel = @"peds\props\school_banner\school_banner_01.skin";
    private const uint DriverBSkinKey = 0x822B4A5A;
    private const uint DriverASkinKey = 0x04BF38F4;
    private const uint DriverBRigKey = 0xEC0843A4;
    private const uint DriverARigKey = 0x51C22F6A;
    private const uint BannerSkinKey = 0xA6B903F4;
    private const uint BannerRigKey = 0x6DDE44D4;
    private const uint SkinType = 0x64112E85;
    private const uint SkeletonType = 0x7330095C;

    [Theory]
    [InlineData("InternalSkinnedModel")]
    [InlineData("InternalSkinnedHead")]
    public void Declarations_LiteralDirectFieldsPreserveAuthoredAlias(string type)
    {
        var qb = Manifest(SkinObject(type, DriverBModel, DriverBRigKey));

        Assert.True(PspPakSkinRigResolver.TryReadDeclarations(qb, false, out var declarations));
        var edge = Assert.Single(declarations);
        Assert.Equal(DriverBSkinKey, edge.SkinKey);
        Assert.Equal(DriverBRigKey, edge.SkeletonKey);
    }

    [Fact]
    public void Declarations_ProfilePrependsRuntimeModelsNamespace()
    {
        var qb = Globals(("profile_GO_SchoolBanner", Struct(
            Field("model", Text(BannerModel)),
            Field("SkeletonName", Name(BannerRigKey)))));

        Assert.True(PspPakSkinRigResolver.TryReadDeclarations(qb, true, out var declarations));
        var edge = Assert.Single(declarations);
        Assert.Equal(BannerSkinKey, edge.SkinKey);
        Assert.NotEqual(Key(BannerModel), edge.SkinKey);
        Assert.Equal(BannerRigKey, edge.SkeletonKey);
    }

    [Theory]
    [InlineData("ExternalPlayer")]
    [InlineData("ExternalPlayerHead")]
    [InlineData("InternalModel")]
    public void Declarations_UnsupportedObjectTypesCannotClaimRig(string type)
    {
        var qb = Manifest(SkinObject(type, DriverBModel, DriverBRigKey));

        Assert.True(PspPakSkinRigResolver.TryReadDeclarations(qb, false, out var declarations));
        var unresolved = Assert.Single(declarations);
        Assert.Equal(DriverBSkinKey, unresolved.SkinKey);
        Assert.Equal(0u, unresolved.SkeletonKey);
    }

    [Theory]
    [InlineData("ExternalModelFile")]
    [InlineData("SkeletonName")]
    public void Declarations_NestedFieldsDoNotSupplyMissingDirectOwnership(string nestedField)
    {
        var fields = new List<QbToken[]>
        {
            Field("Type", Name("InternalSkinnedModel"))
        };
        var model = Field("ExternalModelFile", Text(DriverBModel));
        var rig = Field("SkeletonName", Name(DriverBRigKey));
        fields.Add(nestedField == "ExternalModelFile" ? rig : model);
        fields.Add(Field("Nested", Struct(nestedField == "ExternalModelFile" ? model : rig)));
        var qb = Manifest(Struct(fields.ToArray()));

        Assert.False(PspPakSkinRigResolver.TryReadDeclarations(qb, false, out _));
    }

    [Fact]
    public void Declarations_NestedDecoyCannotOverrideDirectFields()
    {
        var qb = Manifest(Struct(
            Field("Type", Name("InternalSkinnedModel")),
            Field("ExternalModelFile", Text(DriverBModel)),
            Field("SkeletonName", Name(DriverBRigKey)),
            Field("Nested", Struct(
                Field("ExternalModelFile", Text(DriverAModel)),
                Field("SkeletonName", Name(DriverARigKey))))));

        Assert.True(PspPakSkinRigResolver.TryReadDeclarations(qb, false, out var declarations));
        Assert.Equal(new PspPakSkinRigResolver.Declaration(DriverBSkinKey, DriverBRigKey),
            Assert.Single(declarations));
    }

    [Theory]
    [InlineData("Type")]
    [InlineData("ExternalModelFile")]
    [InlineData("SkeletonName")]
    [InlineData("Objects")]
    public void Declarations_DuplicateDirectFieldRejectsManifest(string duplicateField)
    {
        var fields = new List<QbToken[]>
        {
            Field("Type", Name("InternalSkinnedModel")),
            Field("ExternalModelFile", Text(DriverBModel)),
            Field("SkeletonName", Name(DriverBRigKey))
        };
        QbFile qb;
        if (duplicateField == "Objects")
        {
            var objects = Field("Objects", QbArray(Struct(fields.ToArray())));
            qb = Globals(("scene", Struct(objects, objects)));
        }
        else
        {
            fields.Add(fields.Single(field => field[0].NameChecksum == Key(duplicateField)));
            qb = Manifest(Struct(fields.ToArray()));
        }

        Assert.False(PspPakSkinRigResolver.TryReadDeclarations(qb, false, out _));
    }

    [Theory]
    [InlineData("InternalSkinnedModel", DriverARigKey)]
    [InlineData("ExternalPlayer", 0u)]
    public void Declarations_DuplicateObjectsRemainVisibleForAmbiguityRejection(
        string duplicateType, uint expectedRigKey)
    {
        var qb = Manifest(
            SkinObject("InternalSkinnedModel", DriverBModel, DriverBRigKey),
            SkinObject(duplicateType, DriverBModel, DriverARigKey));

        Assert.True(PspPakSkinRigResolver.TryReadDeclarations(qb, false, out var declarations));
        Assert.Equal(2, declarations.Count);
        Assert.All(declarations, edge => Assert.Equal(DriverBSkinKey, edge.SkinKey));
        Assert.Equal(new[] { DriverBRigKey, expectedRigKey },
            declarations.Select(edge => edge.SkeletonKey).ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Declarations_DuplicateManifestGlobalsRejectOwnership(bool bannerProfile)
    {
        var name = bannerProfile ? "profile_GO_SchoolBanner" : "scene";
        var value = bannerProfile
            ? Struct(Field("model", Text(BannerModel)), Field("SkeletonName", Name(BannerRigKey)))
            : Struct(Field("Objects", QbArray(SkinObject(
                "InternalSkinnedModel", DriverBModel, DriverBRigKey))));
        var qb = Globals((name, value), (name, value));

        Assert.False(PspPakSkinRigResolver.TryReadDeclarations(qb, bannerProfile, out _));
    }

    [Theory]
    [InlineData("missing-model")]
    [InlineData("missing-rig")]
    [InlineData("name-instead-of-literal-model")]
    [InlineData("string-instead-of-rig-name")]
    [InlineData("zero-rig")]
    [InlineData("mismatched-container")]
    [InlineData("truncated-container")]
    [InlineData("objects-not-array")]
    [InlineData("non-struct-object")]
    public void Declarations_MalformedOwnershipFailsClosed(string mutation)
    {
        var fields = new List<QbToken[]>
        {
            Field("Type", Name("InternalSkinnedModel")),
            Field("ExternalModelFile", Text(DriverBModel)),
            Field("SkeletonName", Name(DriverBRigKey))
        };
        switch (mutation)
        {
            case "missing-model":
                fields.RemoveAt(1);
                break;
            case "missing-rig":
                fields.RemoveAt(2);
                break;
            case "name-instead-of-literal-model":
                fields[1] = Field("ExternalModelFile", Name(Key(DriverBModel)));
                break;
            case "string-instead-of-rig-name":
                fields[2] = Field("SkeletonName", Text("driver_rig"));
                break;
            case "zero-rig":
                fields[2] = Field("SkeletonName", Name(0u));
                break;
        }

        var qb = mutation switch
        {
            "objects-not-array" => Globals(("scene", Struct(Field("Objects", Struct())))),
            "non-struct-object" => Manifest([Text("not an object")]),
            _ => Manifest(Struct(fields.ToArray()))
        };
        // Even a checksum whose display name resolves to a path is not a literal path.
        qb.LocalNames[Key(DriverBModel)] = DriverBModel;
        if (mutation is "mismatched-container" or "truncated-container")
        {
            var closing = qb.Tokens.FindLastIndex(token => token.Type == QbTokenType.EndStruct);
            if (mutation == "mismatched-container")
            {
                qb.Tokens[closing] = Token(QbTokenType.EndArray);
            }
            else
            {
                qb.Tokens.RemoveAt(closing);
            }
        }

        Assert.False(PspPakSkinRigResolver.TryReadDeclarations(qb, false, out _));
    }

    [Theory]
    [InlineData(@"models\..\driver.skin", false)]
    [InlineData(@"models\.\driver.skin", false)]
    [InlineData(@"models\\driver.skin", false)]
    [InlineData(@"C:\models\driver.skin", false)]
    [InlineData(@"\models\driver.skin", false)]
    [InlineData(@"models\driver?.skin", false)]
    [InlineData(@"models\driver.mdl", false)]
    [InlineData(@"peds\driver.skin", false)]
    [InlineData(@"models\peds\driver.skin", true)]
    [InlineData(@"..\peds\driver.skin", true)]
    public void Declarations_UnsafeOrWrongNamespacePathsRejectOwnership(string path, bool bannerProfile)
    {
        var qb = bannerProfile
            ? Globals(("profile_GO_SchoolBanner", Struct(
                Field("model", Text(path)), Field("SkeletonName", Name(BannerRigKey)))))
            : Manifest(SkinObject("InternalSkinnedModel", path, DriverBRigKey));

        Assert.False(PspPakSkinRigResolver.TryReadDeclarations(qb, bannerProfile, out _));
    }

    [Theory]
    [InlineData(FinalBuild, DriverPackage, 2)]
    [InlineData(Rev1Build, DriverPackage, 2)]
    [InlineData(FinalBuild, SchoolPackage, 1)]
    [InlineData(Rev1Build, SchoolPackage, 1)]
    public void AuthoredPackage_ExactExpectedPairsHaveStrictLittleEndianPreparedRigs(
        string build, string package, int expectedBindings)
    {
        var backend = OpenFixture(build, package);
        try
        {
            Assert.True(PspPakSkinRigResolver.TryRead(backend, out var map));
            Assert.NotNull(map);
            Assert.Same(backend, map.SourceBackend);
            Assert.Equal(Path.GetFullPath(backend.ArchivePath), map.ContainerPath);
            Assert.Equal(expectedBindings, map.SkinEntryCount);
            Assert.Equal(expectedBindings, map.Bindings.Count);
            var expected = ExpectedBindings(package);
            Assert.Equal(expected.Select(edge => edge.SkinKey).Order().ToArray(),
                map.Bindings.Select(edge => edge.SkinNameChecksum).Order().ToArray());

            foreach (var edge in expected)
            {
                var binding = Assert.Single(map.Bindings, value => value.SkinNameChecksum == edge.SkinKey);
                Assert.Equal(edge.RigKey, binding.SkeletonNameChecksum);
                var skin = SkinEntry(backend, edge.SkinKey);
                var rig = RigEntry(backend, edge.RigKey);
                Assert.Equal(skin.Offset, binding.SkinOffset);
                Assert.Equal(skin.Size, binding.SkinSize);
                Assert.Equal(rig.Offset, binding.SkeletonOffset);
                Assert.Equal(rig.Size, binding.SkeletonSize);
                var rigBytes = backend.ReadEntryBytes(rig);
                Assert.Equal(edge.BoneCount * 100 + 176, rigBytes.Length);
                Assert.True(ThawSkeletonFile.IsExactLittleEndianThawSkeleton(rigBytes));
                Assert.False(ThawSkeletonFile.IsExactBigEndianThawSkeleton(rigBytes));
                var mesh = PspGeMeshFile.Parse(backend.ReadEntryBytes(skin));
                Assert.True(mesh.Summary.WeightedVertexCount > 0);
                Assert.True(PspPakSkinRigResolver.TryPrepare(backend, skin, mesh, map, out var prepared));
                Assert.NotNull(prepared);
                Assert.Equal(binding, prepared.Ownership);
                Assert.Equal(edge.BoneCount, prepared.Skeleton.Bones.Length);
            }
        }
        finally
        {
            backend.FileSystem.Dispose();
        }
    }

    [Fact]
    public void Prepare_ForeignBackendAndCopiedEntryCannotBorrowOwnership()
    {
        var backend = OpenFixture(FinalBuild, DriverPackage);
        ArchiveAssetBackend? second = null;
        try
        {
            second = OpenFixture(FinalBuild, DriverPackage);
            Assert.True(PspPakSkinRigResolver.TryRead(backend, out var map));
            Assert.NotNull(map);
            var skin = SkinEntry(backend, DriverBSkinKey);
            var foreignSkin = SkinEntry(second, DriverBSkinKey);
            var mesh = PspGeMeshFile.Parse(backend.ReadEntryBytes(skin));
            var copiedSkin = new ArchiveEntry
            {
                Name = skin.Name,
                Directory = skin.Directory,
                Offset = skin.Offset,
                Size = skin.Size,
                Crc = skin.Crc,
                PakTypeHash = skin.PakTypeHash,
                PakAssetChecksum = skin.PakAssetChecksum,
                InCompanion = skin.InCompanion,
                IsCompressed = skin.IsCompressed,
                CompressedSize = skin.CompressedSize
            };

            Assert.True(PspPakSkinRigResolver.TryPrepare(backend, skin, mesh, map, out _));
            Assert.False(PspPakSkinRigResolver.TryPrepare(backend, copiedSkin, mesh, map, out _));
            Assert.False(PspPakSkinRigResolver.TryPrepare(backend, foreignSkin, mesh, map, out _));
            Assert.False(PspPakSkinRigResolver.TryPrepare(second, foreignSkin, mesh, map, out _));
        }
        finally
        {
            second?.FileSystem.Dispose();
            backend.FileSystem.Dispose();
        }
    }

    [Theory]
    [InlineData(false, "name")]
    [InlineData(false, "offset")]
    [InlineData(false, "size")]
    [InlineData(true, "name")]
    [InlineData(true, "offset")]
    [InlineData(true, "size")]
    public void Prepare_ChangedEntryMetadataCannotReuseSnapshot(bool mutateRig, string field)
    {
        var backend = OpenFixture(FinalBuild, DriverPackage);
        try
        {
            Assert.True(PspPakSkinRigResolver.TryRead(backend, out var map));
            Assert.NotNull(map);
            var skin = SkinEntry(backend, DriverBSkinKey);
            var mesh = PspGeMeshFile.Parse(backend.ReadEntryBytes(skin));
            var entry = mutateRig ? RigEntry(backend, DriverBRigKey) : skin;
            switch (field)
            {
                case "name": entry.Name = "renamed_" + entry.Name; break;
                case "offset": entry.Offset++; break;
                case "size": entry.Size++; break;
            }

            Assert.False(PspPakSkinRigResolver.TryPrepare(backend, skin, mesh, map, out _));
        }
        finally
        {
            backend.FileSystem.Dispose();
        }
    }

    [Fact]
    public void Prepare_SameBoneCountDoesNotAuthorizeSwappedDriverRigPayloads()
    {
        var backend = OpenFixture(FinalBuild, DriverPackage);
        try
        {
            Assert.True(PspPakSkinRigResolver.TryRead(backend, out var map));
            Assert.NotNull(map);
            var rigB = RigEntry(backend, DriverBRigKey);
            var rigA = RigEntry(backend, DriverARigKey);
            var bytesB = backend.ReadEntryBytes(rigB);
            var bytesA = backend.ReadEntryBytes(rigA);
            Assert.Equal(52, ThawSkeletonFile.Parse(bytesB).Bones.Length);
            Assert.Equal(52, ThawSkeletonFile.Parse(bytesA).Bones.Length);
            Assert.Equal(bytesB.Length, bytesA.Length);
            Assert.False(bytesB.SequenceEqual(bytesA));
            Assert.Equal(DriverBRigKey,
                Assert.Single(map.Bindings, edge => edge.SkinNameChecksum == DriverBSkinKey).SkeletonNameChecksum);
            Assert.Equal(DriverARigKey,
                Assert.Single(map.Bindings, edge => edge.SkinNameChecksum == DriverASkinKey).SkeletonNameChecksum);

            (rigA.Offset, rigB.Offset) = (rigB.Offset, rigA.Offset);
            foreach (var skinKey in new[] { DriverASkinKey, DriverBSkinKey })
            {
                var skin = SkinEntry(backend, skinKey);
                var mesh = PspGeMeshFile.Parse(backend.ReadEntryBytes(skin));
                Assert.False(PspPakSkinRigResolver.TryPrepare(backend, skin, mesh, map, out _));
            }
        }
        finally
        {
            backend.FileSystem.Dispose();
        }
    }

    [Theory]
    [InlineData("missing-rig", 1)]
    [InlineData("duplicate-rig", 0)]
    [InlineData("duplicate-skin", 0)]
    [InlineData("wrong-script-type", -1)]
    [InlineData("truncated-script", -1)]
    [InlineData("trailing-script", -1)]
    public void Read_MutatedPhysicalPackageCannotGuessMissingOrAmbiguousOwnership(
        string mutation, int expectedBindings)
    {
        var original = OpenFixture(FinalBuild, DriverPackage);
        byte[] data;
        long scriptOffset;
        try
        {
            data = File.ReadAllBytes(original.ArchivePath);
            scriptOffset = Assert.Single(original.Entries, entry =>
                entry.FullName.EndsWith("cf_legarage_main_scripts.qb.psp", StringComparison.OrdinalIgnoreCase)).Offset;
        }
        finally
        {
            original.FileSystem.Dispose();
        }

        var scriptHeader = FindHeader(data, 0x5D796624, scriptOffset);
        var rigBHeader = FindHeader(data, SkeletonType, 0xA00);
        var rigAHeader = FindHeader(data, SkeletonType, 0x1F00);
        var skinAHeader = FindHeader(data, SkinType, 0x1B010);
        switch (mutation)
        {
            case "missing-rig": WriteU32(data, rigBHeader + 12, 0); break;
            case "duplicate-rig": WriteU32(data, rigAHeader + 12, DriverBRigKey); break;
            case "duplicate-skin": WriteU32(data, skinAHeader + 12, DriverBSkinKey); break;
            case "wrong-script-type": WriteU32(data, scriptHeader, 0xA7F505C4); break;
            case "truncated-script":
                WriteU32(data, scriptHeader + 8, ReadU32(data, scriptHeader + 8) - 1);
                break;
            case "trailing-script":
                var length = ReadU32(data, scriptHeader + 8) + 1;
                Assert.True(scriptOffset + length <= data.Length);
                WriteU32(data, scriptHeader + 8, length);
                WriteU32(data, checked((int)scriptOffset) + 4, length);
                break;
        }

        var root = Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput",
            $"psp-pak-map-{Guid.NewGuid():N}"));
        var copy = Path.Combine(root, "datap", DriverPackage.Replace('/', Path.DirectorySeparatorChar));
        ArchiveAssetBackend? backend = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllBytes(copy, data);
            backend = ArchiveAssetBackend.TryOpen(copy);
            Assert.NotNull(backend);
            var accepted = PspPakSkinRigResolver.TryRead(backend, out var map);
            Assert.Equal(expectedBindings >= 0, accepted);
            if (expectedBindings >= 0)
            {
                Assert.NotNull(map);
                Assert.Equal(expectedBindings, map.Bindings.Count);
                if (expectedBindings == 1)
                {
                    Assert.Equal(DriverASkinKey, Assert.Single(map.Bindings).SkinNameChecksum);
                }
            }
            else
            {
                Assert.Null(map);
            }
        }
        finally
        {
            backend?.FileSystem.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void Read_SchoolPackageCannotBorrowGlobalProfileFromAnotherBuild()
    {
        var original = OpenFixture(FinalBuild, SchoolPackage);
        byte[] data;
        try
        {
            data = File.ReadAllBytes(original.ArchivePath);
        }
        finally
        {
            original.FileSystem.Dispose();
        }

        var root = Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput",
            $"psp-pak-no-profile-{Guid.NewGuid():N}"));
        var copy = Path.Combine(root, "datap", SchoolPackage.Replace('/', Path.DirectorySeparatorChar));
        ArchiveAssetBackend? backend = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.WriteAllBytes(copy, data);
            backend = ArchiveAssetBackend.TryOpen(copy);
            Assert.NotNull(backend);
            Assert.False(PspPakSkinRigResolver.TryRead(backend, out _));
        }
        finally
        {
            backend?.FileSystem.Dispose();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static int FindHeader(byte[] data, uint type, long offset)
    {
        for (var position = 0; position + 32 <= data.Length;)
        {
            var candidateType = ReadU32(data, position);
            if (candidateType == 0xB524565F)
            {
                break;
            }

            if (candidateType == type && position + ReadU32(data, position + 4) == offset)
            {
                return position;
            }

            position += (ReadU32(data, position + 28) & 0x20) != 0 ? 0xC0 : 0x20;
        }

        throw new InvalidDataException($"Fixture does not contain expected header {type:X8}/{offset:X}");
    }

    private static uint ReadU32(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(offset));
    }

    private static void WriteU32(byte[] data, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(offset), value);
    }

    private ArchiveAssetBackend OpenFixture(string build, string package)
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var path = Path.Combine(paths.SampleBuildsDir!, build, "PSP_GAME", "USRDIR", "datap",
            package.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), path);
        var backend = ArchiveAssetBackend.TryOpen(path);
        Assert.NotNull(backend);
        return backend;
    }

    private static (uint SkinKey, uint RigKey, int BoneCount)[] ExpectedBindings(string package)
    {
        return package == DriverPackage
            ? [(DriverBSkinKey, DriverBRigKey, 52), (DriverASkinKey, DriverARigKey, 52)]
            : [(BannerSkinKey, BannerRigKey, 15)];
    }

    private static ArchiveEntry SkinEntry(ArchiveAssetBackend backend, uint key)
    {
        return Assert.Single(backend.Entries, entry => entry.PakTypeHash == SkinType
                                                            && entry.PakAssetChecksum == key);
    }

    private static ArchiveEntry RigEntry(ArchiveAssetBackend backend, uint key)
    {
        return Assert.Single(backend.Entries, entry => entry.PakTypeHash == SkeletonType
                                                            && entry.PakAssetChecksum == key);
    }

    private static QbFile Manifest(params QbToken[][] objects)
    {
        return Globals(("scene", Struct(Field("Objects", QbArray(objects)))));
    }

    private static QbToken[] SkinObject(string type, string model, uint rig)
    {
        return Struct(Field("Type", Name(type)), Field("ExternalModelFile", Text(model)),
            Field("SkeletonName", Name(rig)));
    }

    private static QbFile Globals(params (string Name, QbToken[] Value)[] globals)
    {
        var qb = new QbFile();
        foreach (var (name, value) in globals)
        {
            var start = qb.Tokens.Count;
            qb.Tokens.AddRange(Field(name, value));
            qb.Tokens.Add(Token(QbTokenType.EndOfLine));
            qb.Items.Add(new QbItem
            {
                Kind = QbItemKind.Global,
                NameChecksum = Key(name),
                StartTokenIndex = start,
                EndTokenIndex = qb.Tokens.Count
            });
        }

        qb.Tokens.Add(Token(QbTokenType.EndOfFile));
        return qb;
    }

    private static QbToken[] Field(string name, params QbToken[] value)
    {
        return [Name(name), Token(QbTokenType.Equals), .. value];
    }

    private static QbToken[] Struct(params QbToken[][] fields)
    {
        return [Token(QbTokenType.StartStruct), .. fields.SelectMany(field => field), Token(QbTokenType.EndStruct)];
    }

    private static QbToken[] QbArray(params QbToken[][] values)
    {
        return [Token(QbTokenType.StartArray), .. values.SelectMany(value => value), Token(QbTokenType.EndArray)];
    }

    private static QbToken Text(string value)
    {
        return new QbToken { Type = QbTokenType.String, StringValue = value };
    }

    private static QbToken Name(string value)
    {
        return Name(Key(value));
    }

    private static QbToken Name(uint value)
    {
        return new QbToken { Type = QbTokenType.Name, NameChecksum = value };
    }

    private static QbToken Token(QbTokenType type)
    {
        return new QbToken { Type = type };
    }

    private static uint Key(string value)
    {
        return QbChecksum.HashLower(value);
    }
}