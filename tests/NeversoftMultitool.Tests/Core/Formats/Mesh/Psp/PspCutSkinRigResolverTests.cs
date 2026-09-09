using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using QbChecksum = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public class PspCutSkinRigResolverTests(TestPaths paths)
{
    public enum Ambiguity
    {
        DuplicateDeclaration,
        DuplicateSkinTarget,
        DuplicateSkeletonTarget
    }

    private const string RemixBuild =
        "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";

    private const uint ExtCifStruct = 0x508AE2F2;
    private const uint ExtLegacyCif = 0x5AC14717;
    private const uint ExtSkin = 0xFD8697E1;
    private const uint ExtSke = 0xEDD8D75F;

    private static readonly uint FieldObjects = QbChecksum.HashLower("Objects");
    private static readonly uint FieldObjectName = QbChecksum.HashLower("ObjectName");
    private static readonly uint FieldType = QbChecksum.HashLower("Type");
    private static readonly uint FieldSkeletonName = QbChecksum.HashLower("SkeletonName");

    private static readonly uint TypeInternalSkinnedModel =
        QbChecksum.HashLower("InternalSkinnedModel");

    [Fact]
    public void ArchiveBackend_CutEnumerationIsExplicitOptInAndMatchesPathResolver()
    {
        const uint skinKey = 0x10203040;
        const uint rigKey = 0x50607080;
        var cutPath = WriteCut(
            new Member(0, ExtCifStruct, BuildCif((skinKey, rigKey))),
            new Member(skinKey, ExtSkin, [0x22]),
            new Member(rigKey, ExtSke, [0x33]));
        ArchiveAssetBackend? backend = null;

        try
        {
            Assert.Null(ArchiveAssetBackend.TryOpen(cutPath));

            backend = ArchiveAssetBackend.TryOpenIncludingCut(cutPath);
            Assert.NotNull(backend);
            Assert.Equal(ArchiveAssetType.Cut, backend.Type);
            Assert.True(PspCutSkinRigResolver.TryRead(backend, out var backendMap));
            Assert.NotNull(backendMap);

            Assert.True(PspCutSkinRigResolver.TryRead(cutPath, out var pathMap));
            Assert.NotNull(pathMap);
            Assert.Equal(pathMap.Bindings.ToArray(), backendMap.Bindings.ToArray());
            Assert.Equal(pathMap.SkinEntryCount, backendMap.SkinEntryCount);
            Assert.Equal(pathMap.SkeletonEntryCount, backendMap.SkeletonEntryCount);
            Assert.Equal(pathMap.SkinDeclarationCount, backendMap.SkinDeclarationCount);
            Assert.Equal(pathMap.SkeletonDeclarationCount, backendMap.SkeletonDeclarationCount);
            Assert.Equal(pathMap.UnreferencedSkinEntryCount, backendMap.UnreferencedSkinEntryCount);
        }
        finally
        {
            backend?.FileSystem.Dispose();
            File.Delete(cutPath);
        }
    }

    [Fact]
    public void TryRead_AuthoredKeysSelectOneRigAmongSeveralLocalRigs()
    {
        const uint skinKey = 0x10203040;
        const uint selectedRigKey = 0x50607080;
        const uint compatibleButUnownedRigKey = 0x90A0B0C0;
        const uint unreferencedSkinKey = 0x13579BDF;
        var cutPath = WriteCut(
            new Member(0, ExtCifStruct, BuildCif((skinKey, selectedRigKey))),
            new Member(compatibleButUnownedRigKey, ExtSke, [0x11]),
            new Member(skinKey, ExtSkin, [0x22]),
            new Member(selectedRigKey, ExtSke, [0x33]),
            new Member(unreferencedSkinKey, ExtSkin, [0x44]));

        try
        {
            Assert.True(PspCutSkinRigResolver.TryRead(cutPath, out var map));
            Assert.NotNull(map);
            Assert.Equal(2, map.SkinEntryCount);
            Assert.Equal(2, map.SkeletonEntryCount);
            Assert.Equal(1, map.SkinDeclarationCount);
            Assert.Equal(1, map.SkeletonDeclarationCount);
            Assert.Equal(0, map.MissingSkeletonDeclarationCount);
            Assert.Equal(0, map.UnresolvedSkeletonDeclarationCount);
            Assert.Equal(1, map.UnreferencedSkinEntryCount);

            var binding = Assert.Single(map.Bindings);
            Assert.Equal(skinKey, binding.SkinNameChecksum);
            Assert.Equal(selectedRigKey, binding.SkeletonNameChecksum);
            Assert.EndsWith(".skin.psp", binding.SkinEntryName,
                StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(".ske", binding.SkeletonEntryName,
                StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, binding.SkinSize);
            Assert.Equal(1, binding.SkeletonSize);

            Assert.True(PspCutSkinRigResolver.TryResolve(cutPath, skinKey, out var byKey));
            Assert.Equal(binding, byKey);
            Assert.True(PspCutSkinRigResolver.TryResolve(
                cutPath, binding.SkinEntryName.ToUpperInvariant(), out var byName));
            Assert.Equal(binding, byName);
            Assert.False(PspCutSkinRigResolver.TryResolve(
                cutPath, unreferencedSkinKey, out _));
        }
        finally
        {
            File.Delete(cutPath);
        }
    }

    [Fact]
    public void TryRead_MissingSkeletonDeclarationLeavesSkinOwnerless()
    {
        const uint skinKey = 0x10203040;
        var cutPath = WriteCut(
            new Member(0, ExtCifStruct, BuildCif((skinKey, null))),
            new Member(skinKey, ExtSkin, [0x22]));

        try
        {
            Assert.True(PspCutSkinRigResolver.TryRead(cutPath, out var map));
            Assert.NotNull(map);
            Assert.Empty(map.Bindings);
            Assert.Equal(1, map.SkinDeclarationCount);
            Assert.Equal(0, map.SkeletonDeclarationCount);
            Assert.Equal(1, map.MissingSkeletonDeclarationCount);
            Assert.Equal(0, map.UnreferencedSkinEntryCount);
        }
        finally
        {
            File.Delete(cutPath);
        }
    }

    [Fact]
    public void TryRead_ExternalObjectTypeCannotClaimLocalRig()
    {
        const uint skinKey = 0x10203040;
        const uint rigKey = 0x50607080;
        var cutPath = WriteCut(
            new Member(0, ExtCifStruct, BuildCifWithType(
                skinKey, rigKey, QbChecksum.HashLower("ExternalPlayerHead"))),
            new Member(skinKey, ExtSkin, [0x22]),
            new Member(rigKey, ExtSke, [0x33]));

        try
        {
            Assert.True(PspCutSkinRigResolver.TryRead(cutPath, out var map));
            Assert.NotNull(map);
            Assert.Empty(map.Bindings);
            Assert.Equal(1, map.UnresolvedSkeletonDeclarationCount);
        }
        finally
        {
            File.Delete(cutPath);
        }
    }

    [Theory]
    [InlineData(Ambiguity.DuplicateDeclaration)]
    [InlineData(Ambiguity.DuplicateSkinTarget)]
    [InlineData(Ambiguity.DuplicateSkeletonTarget)]
    public void TryRead_AmbiguousAuthoredEdgeLeavesSkinOwnerless(Ambiguity ambiguity)
    {
        const uint skinKey = 0x10203040;
        const uint rigKey = 0x50607080;
        var declarations = ambiguity == Ambiguity.DuplicateDeclaration
            ? BuildCif((skinKey, rigKey), (skinKey, rigKey))
            : BuildCif((skinKey, rigKey));
        var members = new List<Member>
        {
            new(0, ExtCifStruct, declarations),
            new(skinKey, ExtSkin, [0x22]),
            new(rigKey, ExtSke, [0x33])
        };
        if (ambiguity == Ambiguity.DuplicateSkinTarget)
        {
            members.Add(new Member(skinKey, ExtSkin, [0x44]));
        }

        if (ambiguity == Ambiguity.DuplicateSkeletonTarget)
        {
            members.Add(new Member(rigKey, ExtSke, [0x55]));
        }

        var cutPath = WriteCut(members.ToArray());

        try
        {
            Assert.True(PspCutSkinRigResolver.TryRead(cutPath, out var map));
            Assert.NotNull(map);
            Assert.Empty(map.Bindings);
            Assert.False(PspCutSkinRigResolver.TryResolve(cutPath, skinKey, out _));
        }
        finally
        {
            File.Delete(cutPath);
        }
    }

    [Fact]
    public void TryRead_DuplicateObjectNameFieldRejectsMalformedCifStruct()
    {
        const uint skinKey = 0x10203040;
        const uint rigKey = 0x50607080;
        var cutPath = WriteCut(
            new Member(0, ExtCifStruct, BuildCifWithDuplicateObjectName(skinKey, rigKey)),
            new Member(skinKey, ExtSkin, [0x22]),
            new Member(rigKey, ExtSke, [0x33]));

        try
        {
            Assert.False(PspCutSkinRigResolver.TryRead(cutPath, out var map));
            Assert.Null(map);
        }
        finally
        {
            File.Delete(cutPath);
        }
    }

    [Fact]
    public void TryRead_NonPspCutNeverEntersRemixOwnershipDomain()
    {
        var cutPath = WriteCutWithSuffix(
            ".cut.ps2",
            new Member(0, ExtCifStruct, BuildCif((0x10203040, 0x50607080))));

        try
        {
            Assert.False(PspCutSkinRigResolver.TryRead(cutPath, out _));
        }
        finally
        {
            File.Delete(cutPath);
        }
    }

    [Fact]
    public void TryRead_CameraOnlyPspCutIsAValidEmptyOwnershipDomain()
    {
        const uint extCam = 0x05CA1497;
        var cutPath = WriteCut(new Member(0, extCam, [0x00]));

        try
        {
            Assert.True(PspCutSkinRigResolver.TryRead(cutPath, out var map));
            Assert.NotNull(map);
            Assert.Empty(map.Bindings);
            Assert.Equal(0, map.SkinEntryCount);
            Assert.Equal(0, map.SkeletonEntryCount);
            Assert.Equal(0, map.SkinDeclarationCount);
        }
        finally
        {
            File.Delete(cutPath);
        }
    }

    [Fact]
    public void TryRead_LegacyCifUsesItsAuthoredModelAndSkeletonKeys()
    {
        const uint objectKey = 0x01020304;
        const uint skinKey = 0x10203040;
        const uint rigKey = 0x50607080;
        var cutPath = WriteCut(
            new Member(0, ExtLegacyCif, BuildLegacyCif(objectKey, skinKey, rigKey)),
            new Member(skinKey, ExtSkin, [0x22]),
            new Member(rigKey, ExtSke, [0x33]));

        try
        {
            Assert.True(PspCutSkinRigResolver.TryRead(cutPath, out var map));
            Assert.NotNull(map);
            var binding = Assert.Single(map.Bindings);
            Assert.Equal(skinKey, binding.SkinNameChecksum);
            Assert.Equal(rigKey, binding.SkeletonNameChecksum);
        }
        finally
        {
            File.Delete(cutPath);
        }
    }

    [CorpusFact]
    public void RemixCutCorpus_PinsExactAuthoredOwnershipSubset()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var cuts = paths.FindSampleFiles(RemixBuild, "*.cut.psp")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(78, cuts.Length);

        var skinEntries = 0;
        var skeletonEntries = 0;
        var skinDeclarations = 0;
        var skeletonDeclarations = 0;
        var bindings = 0;
        var missingSkeletonDeclarations = 0;
        var unresolvedSkeletonDeclarations = 0;
        var unreferencedSkins = 0;
        var exactCutSkeletons = 0;
        foreach (var cut in cuts)
        {
            ArchiveAssetBackend? backend = null;
            try
            {
                backend = ArchiveAssetBackend.TryOpenIncludingCut(cut);
                Assert.NotNull(backend);
                Assert.Equal(ArchiveAssetType.Cut, backend.Type);
                Assert.True(PspCutSkinRigResolver.TryRead(backend, out var map), cut);
                Assert.NotNull(map);
                skinEntries += map.SkinEntryCount;
                skeletonEntries += map.SkeletonEntryCount;
                skinDeclarations += map.SkinDeclarationCount;
                skeletonDeclarations += map.SkeletonDeclarationCount;
                bindings += map.Bindings.Count;
                missingSkeletonDeclarations += map.MissingSkeletonDeclarationCount;
                unresolvedSkeletonDeclarations += map.UnresolvedSkeletonDeclarationCount;
                unreferencedSkins += map.UnreferencedSkinEntryCount;

                foreach (var skeletonEntry in backend.Entries.Where(static entry =>
                             entry.Name.EndsWith(".ske", StringComparison.OrdinalIgnoreCase)))
                {
                    Assert.True(
                        SkeletonFile.TryParseCutsceneThugFormat(
                            backend.ReadEntryBytes(skeletonEntry), out _),
                        $"{cut}::{skeletonEntry.Name}");
                    exactCutSkeletons++;
                }

                foreach (var binding in map.Bindings)
                {
                    var skinEntry = Assert.Single(backend.Entries, entry =>
                        entry.Crc == binding.SkinNameChecksum
                        && entry.Offset == binding.SkinOffset
                        && entry.Size == binding.SkinSize
                        && string.Equals(
                            entry.Name,
                            binding.SkinEntryName,
                            StringComparison.OrdinalIgnoreCase));
                    var skinSource = new ArchiveAssetSource(backend, skinEntry);
                    var mesh = PspGeMeshFile.Parse(skinSource.ReadBytes());

                    Assert.True(
                        PspCutSkinRigResolver.TryPrepare(
                            backend,
                            skinEntry,
                            mesh,
                            map,
                            out var prepared),
                        $"{cut}::{binding.SkinEntryName} -> {binding.SkeletonEntryName}");
                    Assert.NotNull(prepared);
                    Assert.Equal(binding, prepared.Ownership);
                }
            }
            finally
            {
                backend?.FileSystem.Dispose();
            }
        }

        Assert.Equal(715, skinEntries);
        Assert.Equal(649, skeletonEntries);
        Assert.Equal(628, skinDeclarations);
        Assert.Equal(597, skeletonDeclarations);
        Assert.Equal(561, bindings);
        Assert.Equal(31, missingSkeletonDeclarations);
        Assert.Equal(36, unresolvedSkeletonDeclarations);
        Assert.Equal(87, unreferencedSkins);
        Assert.Equal(649, exactCutSkeletons);

        var peach = paths.FindSampleFile(RemixBuild, "at_peachsceneprt1.cut.psp");
        Assert.NotNull(peach);
        Assert.True(PspCutSkinRigResolver.TryResolve(peach, 0xB2B6F5AE, out var body));
        Assert.Equal(0xBD8EA933u, body!.SkeletonNameChecksum);
        Assert.True(PspCutSkinRigResolver.TryResolve(peach, 0xB2B6F5AF, out var head));
        Assert.Equal(0x749C26BAu, head!.SkeletonNameChecksum);
    }

    [CorpusFact]
    public void RemixPeachAuthoredOwner_EmitsWeightedPortableGeometry()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var peach = paths.FindSampleFile(RemixBuild, "at_peachsceneprt1.cut.psp");
        Assert.NotNull(peach);
        ArchiveAssetBackend? backend = null;
        ArchiveAssetBackend? secondBackend = null;
        try
        {
            backend = ArchiveAssetBackend.TryOpenIncludingCut(peach);
            Assert.NotNull(backend);
            Assert.True(PspCutSkinRigResolver.TryRead(backend, out var map));
            Assert.NotNull(map);
            Assert.True(PspCutSkinRigResolver.TryResolve(map, 0xB2B6F5AE, out var binding));
            Assert.NotNull(binding);

            var skinEntry = Assert.Single(backend.Entries, entry =>
                entry.Crc == binding.SkinNameChecksum
                && entry.Offset == binding.SkinOffset
                && entry.Size == binding.SkinSize
                && string.Equals(
                    entry.Name,
                    binding.SkinEntryName,
                    StringComparison.OrdinalIgnoreCase));
            var skinSource = new ArchiveAssetSource(backend, skinEntry);
            var parsed = PspGeMeshFile.Parse(skinSource.ReadBytes());
            Assert.True(parsed.Summary.WeightedVertexCount > 0);
            Assert.True(PspCutSkinRigResolver.TryPrepare(
                backend,
                skinEntry,
                parsed,
                map,
                out var prepared));
            Assert.NotNull(prepared);

            // An entry and map from another handle to the same physical CUT are
            // still a different ownership domain and must fail closed.
            secondBackend = ArchiveAssetBackend.TryOpenIncludingCut(peach);
            Assert.NotNull(secondBackend);
            var foreignSkinEntry = Assert.Single(secondBackend.Entries, entry =>
                entry.Crc == binding.SkinNameChecksum
                && entry.Offset == binding.SkinOffset
                && entry.Size == binding.SkinSize
                && string.Equals(
                    entry.Name,
                    binding.SkinEntryName,
                    StringComparison.OrdinalIgnoreCase));
            Assert.False(PspCutSkinRigResolver.TryPrepare(
                backend,
                foreignSkinEntry,
                parsed,
                map,
                out _));
            Assert.False(PspCutSkinRigResolver.TryPrepare(
                secondBackend,
                foreignSkinEntry,
                parsed,
                map,
                out _));

            var document = new MeshModelParser().Parse(new MeshImportRequest
            {
                Source = skinSource,
                FileName = binding.SkinEntryName,
                OutputStem = "peach_authored_body",
                SourceKind = ModelSourceKind.XbxScene,
                PreparedSkeleton = prepared.Skeleton,
                PreparedSkeletonSourceName = binding.SkeletonEntryName
            });

            Assert.Equal(
                prepared.Skeleton.Bones.Length,
                Assert.Single(document.Skeletons).Bones.Count);
            Assert.Contains(
                document.Meshes.SelectMany(static mesh => mesh.Primitives),
                static primitive => primitive.Skin != null);
            var exported = new GltfModelExporter().BuildGlbBytes(document);
            Assert.NotNull(exported.GlbBytes);
            Assert.True(exported.Triangles > 0);
        }
        finally
        {
            secondBackend?.FileSystem.Dispose();
            backend?.FileSystem.Dispose();
        }
    }

    private static byte[] BuildCif(params (uint ObjectName, uint? SkeletonName)[] objects)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)12); // ESymbolType ARRAY
        writer.Write(FieldObjects);
        writer.Write((byte)10); // homogeneous STRUCTURE elements
        writer.Write(checked((ushort)objects.Length));
        foreach (var (objectName, skeletonName) in objects)
        {
            WriteName(writer, FieldObjectName, objectName);
            WriteName(writer, FieldType, TypeInternalSkinnedModel);
            if (skeletonName is { } skeleton)
            {
                WriteName(writer, FieldSkeletonName, skeleton);
            }

            writer.Write((byte)0); // object struct terminator
        }

        writer.Write((byte)0); // root struct terminator
        return stream.ToArray();
    }

    private static byte[] BuildCifWithDuplicateObjectName(uint skinKey, uint rigKey)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)12);
        writer.Write(FieldObjects);
        writer.Write((byte)10);
        writer.Write((ushort)1);
        WriteName(writer, FieldObjectName, skinKey);
        WriteName(writer, FieldObjectName, skinKey);
        WriteName(writer, FieldType, TypeInternalSkinnedModel);
        WriteName(writer, FieldSkeletonName, rigKey);
        writer.Write((byte)0);
        writer.Write((byte)0);
        return stream.ToArray();
    }

    private static byte[] BuildCifWithType(uint skinKey, uint rigKey, uint typeKey)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write((byte)12);
        writer.Write(FieldObjects);
        writer.Write((byte)10);
        writer.Write((ushort)1);
        WriteName(writer, FieldObjectName, skinKey);
        WriteName(writer, FieldType, typeKey);
        WriteName(writer, FieldSkeletonName, rigKey);
        writer.Write((byte)0);
        writer.Write((byte)0);
        return stream.ToArray();
    }

    private static byte[] BuildLegacyCif(uint objectKey, uint skinKey, uint rigKey)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(1u);
        writer.Write(1);
        writer.Write(objectKey);
        writer.Write(skinKey);
        writer.Write(rigKey);
        writer.Write(0u); // animation key
        writer.Write(0u); // flags
        return stream.ToArray();
    }

    private static void WriteName(BinaryWriter writer, uint field, uint value)
    {
        writer.Write((byte)13); // ESymbolType NAME
        writer.Write(field);
        writer.Write(value);
    }

    private static string WriteCut(params Member[] members)
    {
        return WriteCutWithSuffix(".cut.psp", members);
    }

    private static string WriteCutWithSuffix(string suffix, params Member[] members)
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            "NmtPspCutOwnership_" + Guid.NewGuid().ToString("N") + suffix);
        var dataOffset = checked(8 + members.Length * 16);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.ASCII, true))
        {
            writer.Write(1u);
            writer.Write(members.Length);
            var offset = dataOffset;
            foreach (var member in members)
            {
                writer.Write(offset);
                writer.Write(member.Payload.Length);
                writer.Write(member.NameChecksum);
                writer.Write(member.ExtensionChecksum);
                offset = checked(offset + member.Payload.Length);
            }

            foreach (var member in members)
            {
                writer.Write(member.Payload);
            }
        }

        File.WriteAllBytes(path, stream.ToArray());
        return path;
    }

    private sealed record Member(
        uint NameChecksum,
        uint ExtensionChecksum,
        byte[] Payload);
}