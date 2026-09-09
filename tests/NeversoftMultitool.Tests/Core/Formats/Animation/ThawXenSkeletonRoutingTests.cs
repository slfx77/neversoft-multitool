using System.Numerics;
using System.Security.Cryptography;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene.Skeleton;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.Core.Formats.Animation;

public sealed class ThawXenSkeletonRoutingTests(TestPaths paths)
{
    private const string ThawX360Build =
        "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";

    private const string P8X360Build =
        "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";

    private const string P8Ps3Build =
        "Tony Hawk's Project 8 (2006-10-5, PS3 - Final)";

    private const string Thps4Ps2Build =
        "Tony Hawk's Pro Skater 4 (2002-9-30, PS2 - Final)";

    private static readonly (
        string Build,
        string Pattern,
        int Count,
        long Bytes,
        int Bones,
        int Unique)[] LaterBuilds =
        [
            (P8X360Build, "*.ske.xen", 429, 3_606_768, 31_726, 142),
            ("Tony Hawk's Proving Ground (2007-8-30, X360 - Final)",
                "*.ske.xen", 143, 1_598_452, 14_082, 138),
            ("Tony Hawk's Project 8 (2006-10-5, PS3 - Final)",
                "*.ske.ps3", 161, 1_185_840, 10_422, 142),
            ("Tony Hawk's Proving Ground (2007-8-31, PS3 - Final)",
                "*.ske.ps3", 2, 2_136, 18, 1)
        ];

    [CorpusFact]
    public void Corpus_All348ThawXenSkeletonsRouteThroughExactParser()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var files = paths.FindSampleFiles(ThawX360Build, "*.ske.xen")
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(348, files.Length);

        long bytes = 0;
        var bones = 0;
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var data = File.ReadAllBytes(file);
            Assert.True(SkeletonAssetLoader.IsSkeletonFileName(file));
            Assert.True(ArchiveSourceRigCatalog.IsCandidateEntryName(file));
            Assert.True(ThawSkeletonFile.IsThawSkeleton(data));
            Assert.True(ThawSkeletonFile.IsExactBigEndianThawSkeleton(data));
            Assert.True(SkeletonAssetLoader.IsExactThawXenMeshSkeleton(file, data));

            var rig = SkaAnimationSourceRig.Load(new FileSystemAssetSource(file));
            Assert.InRange(rig.BoneCount, 2, 52);
            for (var index = 0; index < rig.BoneCount; index++)
            {
                var bone = rig.Skeleton.Bones[index];
                Assert.InRange(bone.ParentIndex, -1, index - 1);
                AssertFinite(bone.LocalTranslation);
                AssertFinite(bone.LocalRotation);
                AssertFinite(bone.InverseBindMatrix);
            }

            bytes += data.Length;
            bones += rig.BoneCount;
            hashes.Add(Convert.ToHexString(SHA256.HashData(data)));
        }

        Assert.Equal(1_239_748, bytes);
        Assert.Equal(11_785, bones);
        Assert.Equal(230, hashes.Count);
    }

    [CorpusFact]
    public void Corpus_All735LaterXenAndPs3SkeletonsRouteThroughExactParser()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var total = 0;
        long bytes = 0;
        var bones = 0;
        var hashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (build, pattern, expectedCount, expectedBytes, expectedBones, expectedUnique)
                 in LaterBuilds)
        {
            var files = paths.FindSampleFiles(build, pattern).ToArray();
            Assert.Equal(expectedCount, files.Length);
            Assert.Equal(expectedBytes, files.Sum(static file => new FileInfo(file).Length));

            var buildBones = 0;
            var buildHashes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in files)
            {
                var data = File.ReadAllBytes(file);
                Assert.False(ThawSkeletonFile.IsThawSkeleton(data));
                Assert.True(NextGenSkeletonFile.IsNextGenSkeleton(data));
                Assert.True(SkeletonAssetLoader.IsSkeletonFileName(file));
                Assert.True(ArchiveSourceRigCatalog.IsCandidateEntryName(file));
                Assert.False(SkeletonAssetLoader.IsExplicitMeshSkeletonFileName(file));

                var rig = SkeletonAssetLoader.Parse(Path.GetFileName(file), data);
                Assert.InRange(rig.Bones.Length, 2, 123);
                for (var index = 0; index < rig.Bones.Length; index++)
                {
                    var bone = rig.Bones[index];
                    Assert.InRange(bone.ParentIndex, -1, index - 1);
                    AssertFinite(bone.LocalTranslation);
                    AssertFinite(bone.LocalRotation);
                    AssertFinite(bone.InverseBindMatrix);
                }

                buildBones += rig.Bones.Length;
                bones += rig.Bones.Length;
                var hash = Convert.ToHexString(SHA256.HashData(data));
                buildHashes.Add(hash);
                hashes.Add(hash);
                total++;
                bytes += data.Length;
            }

            Assert.Equal(expectedBones, buildBones);
            Assert.Equal(expectedUnique, buildHashes.Count);
        }

        Assert.Equal(735, total);
        Assert.Equal(6_393_196, bytes);
        Assert.Equal(56_248, bones);
        Assert.Equal(280, hashes.Count);
    }

    [CorpusFact]
    public void ProjectEight_XenAndPs3RigPayloadSetsAreExactlyEqual()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var xen = paths.FindSampleFiles(P8X360Build, "*.ske.xen")
            .Select(static file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))))
            .ToHashSet(StringComparer.Ordinal);
        var ps3 = paths.FindSampleFiles(P8Ps3Build, "*.ske.ps3")
            .Select(static file => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Equal(142, xen.Count);
        Assert.Equal(142, ps3.Count);
        Assert.True(xen.SetEquals(ps3));
    }

    [CorpusFact]
    public void Cli_ExplicitP8LaterRigExportsMatchingHumanDefaultAnimation()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var skeletonPath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "ZONES", "global.pak", "human.ske.xen");
        var clipPath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "PAK", "perm_anims.pak",
            "human_default.ska.xen");
        Assert.SkipWhen(!File.Exists(skeletonPath) || !File.Exists(clipPath),
            "P8 Xbox 360 human skeleton/default animation fixtures are not available");
        Assert.Equal(11_464, new FileInfo(skeletonPath).Length);
        Assert.Equal(3_916, new FileInfo(clipPath).Length);

        var rig = SkaCommand.LoadSkeleton(skeletonPath);
        var animation = SkaFile.Parse(
            File.ReadAllBytes(clipPath), SkaCommand.FindCompressTable(clipPath));
        Assert.Equal(101, rig.Bones.Length);
        Assert.Equal(0x28u, animation.Version);
        Assert.Equal(101, animation.BoneTracks.Length);
        Assert.Equal(101, animation.BoneTracks.Sum(static track => track.RotationKeys.Length));
        Assert.Equal(101, animation.BoneTracks.Sum(static track => track.TranslationKeys.Length));
        Assert.Empty(animation.CustomKeys);

        var output = Path.Combine(
            Path.GetTempPath(), "nmt-p8-later-rig-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exitCode = SkaCommand.Execute(
                clipPath,
                output,
                false,
                skeletonPath,
                null,
                null,
                null,
                skeletonPath,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, exitCode);

            var glbPath = Path.Combine(output, "human_default.glb");
            Assert.True(File.Exists(glbPath));
            var model = ModelRoot.Load(glbPath);
            Assert.Empty(model.LogicalMeshes);
            Assert.Empty(model.LogicalSkins);
            Assert.Equal(200, Assert.Single(model.LogicalAnimations).Channels.Count);
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }
        }
    }

    [CorpusFact]
    public void ProjectEight_ProHawkOwnerAndHumanDefaultSourceRigAreExactCrossPlatform()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var xenTargetPath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "ZONES", "global.pak",
            "0059B561.ske.xen");
        var xenSourcePath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "ZONES", "global.pak",
            "human.ske.xen");
        var xenClipPath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "PAK", "perm_anims.pak",
            "human_default.ska.xen");
        var xenCasPath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "PAK", "cas.pak",
            "D162EA2E.qb.xen");
        var ps3TargetPath = BuildCorpusPath(
            P8Ps3Build, "PS3_GAME", "USRDIR", "DATA", "ZONES", "global.pak",
            "0059B561.ske.ps3");
        var ps3SourcePath = BuildCorpusPath(
            P8Ps3Build, "PS3_GAME", "USRDIR", "DATA", "ZONES", "global.pak",
            "human.ske.ps3");
        var ps3ClipPath = BuildCorpusPath(
            P8Ps3Build, "PS3_GAME", "USRDIR", "DATA", "PAK", "perm_anims.pak",
            "human_default.ska.ps3");
        var ps3CasPath = BuildCorpusPath(
            P8Ps3Build, "PS3_GAME", "USRDIR", "DATA", "PAK", "cas.pak",
            "D162EA2E.qb.ps3");
        var fixtures = new[]
        {
            xenTargetPath, xenSourcePath, xenClipPath, xenCasPath,
            ps3TargetPath, ps3SourcePath, ps3ClipPath, ps3CasPath
        };
        Assert.SkipWhen(fixtures.Any(static path => !File.Exists(path)),
            "P8 Pro Hawk ownership/default-pose fixtures are not available");

        var xenTargetData = File.ReadAllBytes(xenTargetPath);
        var xenSourceData = File.ReadAllBytes(xenSourcePath);
        var xenClipData = File.ReadAllBytes(xenClipPath);
        Assert.Equal(
            "AFE09B5157E14B4C88E4489E4273034C936F1D375CE9367A61FC5222B07A33E6",
            Convert.ToHexString(SHA256.HashData(xenTargetData)));
        Assert.Equal(
            "72E25D8770AE955922F9F928B7A48AA291227876535137C947B47B60A0DC55F3",
            Convert.ToHexString(SHA256.HashData(xenSourceData)));
        Assert.Equal(
            "D5EE6754A7F5A95AA81CFE703AC434396C2D7F5B687DCECB4944173433E2789C",
            Convert.ToHexString(SHA256.HashData(xenClipData)));
        Assert.Equal(xenTargetData, File.ReadAllBytes(ps3TargetPath));
        Assert.Equal(xenSourceData, File.ReadAllBytes(ps3SourcePath));
        Assert.Equal(xenClipData, File.ReadAllBytes(ps3ClipPath));

        // CAS_BODY owns the model→target-rig edge on both platforms. This is a
        // direct association serialized in the source, not a basename or bone-count guess.
        var meshName = "models/Skater_Pro/pro_hawk.skin"u8;
        ReadOnlySpan<byte> targetRigKey = [0x00, 0x59, 0xB5, 0x61];
        foreach (var casPath in new[] { xenCasPath, ps3CasPath })
        {
            var casData = File.ReadAllBytes(casPath);
            Assert.Equal(5740, casData.AsSpan().IndexOf(meshName));
            Assert.Equal(5780, casData.AsSpan().IndexOf(targetRigKey));
        }

        var target = NextGenSkeletonFile.Parse(xenTargetData);
        var source = NextGenSkeletonFile.Parse(xenSourceData);
        var sourceRig = SkaAnimationSourceRig.Load(new FileSystemAssetSource(xenSourcePath));
        var ps3SourceRig = SkaAnimationSourceRig.Load(new FileSystemAssetSource(ps3SourcePath));
        var plan = SkaAnimationBindingPlan.Create(target, sourceRig);
        Assert.True(sourceRig.IsExactLaterXen);
        Assert.False(sourceRig.IsExactLaterPs3);
        Assert.False(ps3SourceRig.IsExactLaterXen);
        Assert.True(ps3SourceRig.IsExactLaterPs3);
        Assert.Equal(101, plan.ExpectedTrackCount);
        Assert.Equal(101, plan.BoneMap!.MappedBoneCount);
        Assert.Equal(Enumerable.Range(0, 101).ToArray(), plan.BoneMap.ToArray());
        Assert.All(Enumerable.Range(0, 101), index =>
        {
            Assert.Equal(source.Bones[index].NameChecksum, target.Bones[index].NameChecksum);
            Assert.Equal(source.Bones[index].ParentChecksum, target.Bones[index].ParentChecksum);
        });

        var animation = SkaFile.Parse(
            xenClipData, SkaCommand.FindCompressTable(xenClipPath));
        Assert.Equal(101, animation.BoneTracks.Length);
        var minimumConvertedRotationDot = 1f;
        var minimumSerializedRotationDot = 1f;
        var maximumSourceTranslationDistance = 0f;
        var maximumTargetTranslationDistance = 0f;
        for (var index = 0; index < 101; index++)
        {
            var rotation = Assert.Single(animation.BoneTracks[index].RotationKeys).Rotation;
            var translation = Assert.Single(
                animation.BoneTracks[index].TranslationKeys).Translation;
            minimumConvertedRotationDot = MathF.Min(
                minimumConvertedRotationDot,
                MathF.Abs(Quaternion.Dot(rotation, source.Bones[index].LocalRotation)));
            minimumSerializedRotationDot = MathF.Min(
                minimumSerializedRotationDot,
                MathF.Abs(Quaternion.Dot(
                    Quaternion.Conjugate(rotation),
                    source.Bones[index].LocalRotation)));
            maximumSourceTranslationDistance = MathF.Max(
                maximumSourceTranslationDistance,
                Vector3.Distance(translation, source.Bones[index].LocalTranslation));
            maximumTargetTranslationDistance = MathF.Max(
                maximumTargetTranslationDistance,
                Vector3.Distance(translation, target.Bones[index].LocalTranslation));
        }

        Assert.True(minimumConvertedRotationDot > 0.999999f,
            $"minimum converted rotation dot was {minimumConvertedRotationDot:R}");
        Assert.True(minimumSerializedRotationDot < 0.000001f,
            $"serialized negative-control dot was {minimumSerializedRotationDot:R}");
        Assert.True(maximumSourceTranslationDistance < 0.005f,
            $"maximum source translation distance was {maximumSourceTranslationDistance:R}");
        Assert.True(maximumTargetTranslationDistance > 0.02f,
            $"target negative-control distance was {maximumTargetTranslationDistance:R}");
    }

    [CorpusFact]
    public void Cli_ExplicitP8SourceAndOwnedProHawkTargetExportNativeAnimatedSkinOnBothPlatforms()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        AssertP8NativeAnimatedSkin(
            P8X360Build,
            ["DATA", "COMPRESSED", "PAK", "cas_shared.pak", "Pro_Hawk.skin.xen"],
            ["DATA", "COMPRESSED", "ZONES", "global.pak", "0059B561.ske.xen"],
            ["DATA", "COMPRESSED", "ZONES", "global.pak", "human.ske.xen"],
            ["DATA", "COMPRESSED", "PAK", "perm_anims.pak", "human_default.ska.xen"]);
        AssertP8NativeAnimatedSkin(
            P8Ps3Build,
            ["PS3_GAME", "USRDIR", "DATA", "MODELS", "SKATER_PRO", "pro_hawk.skin.ps3"],
            ["PS3_GAME", "USRDIR", "DATA", "ZONES", "global.pak", "0059B561.ske.ps3"],
            ["PS3_GAME", "USRDIR", "DATA", "ZONES", "global.pak", "human.ske.ps3"],
            ["PS3_GAME", "USRDIR", "DATA", "PAK", "perm_anims.pak", "human_default.ska.ps3"]);
    }

    [CorpusFact]
    public void Core_P8NativeAnimationRejectsPartialMapAndPgV48Clip()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var skinPath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "PAK", "cas_shared.pak",
            "Pro_Hawk.skin.xen");
        var targetPath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "ZONES", "global.pak",
            "0059B561.ske.xen");
        var sourcePath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "ZONES", "global.pak",
            "human.ske.xen");
        var p8ClipPath = BuildCorpusPath(
            P8X360Build, "DATA", "COMPRESSED", "PAK", "perm_anims.pak",
            "human_default.ska.xen");
        const string pgBuild = "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)";
        var pgClipPath = BuildCorpusPath(
            pgBuild, "DATA", "COMPRESSED", "CUTSCENES", "bam_mugging_cam0.pak",
            "cutscene_00001000.ska.xen");
        Assert.SkipWhen(
            !File.Exists(skinPath) || !File.Exists(targetPath) || !File.Exists(sourcePath)
            || !File.Exists(p8ClipPath) || !File.Exists(pgClipPath),
            "P8 native and PG v0x48 negative-control fixtures are not available");

        var target = NextGenSkeletonFile.Parse(File.ReadAllBytes(targetPath));
        var source = NextGenSkeletonFile.Parse(File.ReadAllBytes(sourcePath));
        var p8Animation = SkaFile.Parse(
            File.ReadAllBytes(p8ClipPath), SkaCommand.FindCompressTable(p8ClipPath));
        var pgAnimation = SkaFile.Parse(
            File.ReadAllBytes(pgClipPath), SkaCommand.FindCompressTable(pgClipPath));
        Assert.Equal(0x48u, pgAnimation.Version);
        Assert.Equal(101, pgAnimation.BoneTracks.Length);

        var extra = new Ps2Bone
        {
            NameChecksum = 0xDEADBEEF,
            ParentChecksum = source.Bones[0].NameChecksum,
            FlipChecksum = 0,
            ParentIndex = 0,
            LocalRotation = Quaternion.Identity,
            LocalTranslation = Vector3.Zero,
            InverseBindMatrix = Matrix4x4.Identity
        };
        var partialSource = new Ps2Skeleton
        {
            Version = source.Version,
            Flags = source.Flags,
            Bones = [.. source.Bones, extra]
        };
        var partialMap = SkaQbKeyBoneMap.Create(partialSource, target);
        Assert.Equal(102, partialMap.SourceBoneCount);
        Assert.Equal(101, partialMap.MappedBoneCount);

        MeshImportRequest Request(
            SkaAnimation animation,
            SkaQbKeyBoneMap map)
        {
            return new MeshImportRequest
            {
                Source = new FileSystemAssetSource(skinPath),
                FileName = Path.GetFileName(skinPath),
                OutputStem = "pro_hawk",
                SourceKind = ModelSourceKind.XbxScene,
                PreparedSkeleton = target,
                PreparedSkeletonSourceName = Path.GetFileName(targetPath),
                PreparedSkeletonIsExactLaterXen = true,
                SkaSourceSkeletonSourceName = Path.GetFileName(sourcePath),
                SkaSourceSkeletonIsExactLaterXen = true,
                SkaAnimations = [("negative", animation)],
                SkaQbKeyBoneMap = map
            };
        }

        var partialError = Assert.Throws<InvalidDataException>(() =>
            new MeshModelParser().Parse(Request(p8Animation, partialMap)));
        Assert.Contains("partial retarget", partialError.Message);

        var exactMap = SkaQbKeyBoneMap.Create(source, target);
        Assert.Equal(exactMap.SourceBoneCount, exactMap.MappedBoneCount);
        var pgError = Assert.Throws<InvalidDataException>(() =>
            new MeshModelParser().Parse(Request(pgAnimation, exactMap)));
        Assert.Contains("only for Project 8", pgError.Message);
    }

    [CorpusFact]
    public void Cli_ExplicitThawXenRigExportsMatchingXenAnimation()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var skeletonPath = CorpusPath(
            "Compressed", "Worlds", "worldZones", "Z_BH", "z_bh.pak",
            "Ped_Female.ske.xen");
        var clipPath = CorpusPath(
            "Compressed", "Worlds", "worldZones", "Z_BH", "z_bh.pak", "anims",
            "ped_supermodels", "ped_f_walkcycle01.ska.ska.xen");
        Assert.SkipWhen(!File.Exists(skeletonPath) || !File.Exists(clipPath),
            "THAW Xbox 360 skeleton/animation fixtures are not available");
        Assert.Equal(5_376, new FileInfo(skeletonPath).Length);
        Assert.Equal(2_616, new FileInfo(clipPath).Length);

        var rig = SkaCommand.LoadSkeleton(skeletonPath);
        var animation = SkaFile.Parse(
            File.ReadAllBytes(clipPath), SkaCommand.FindCompressTable(clipPath));
        Assert.Equal(52, rig.Bones.Length);
        Assert.Equal(0x28u, animation.Version);
        Assert.Equal(52, animation.BoneTracks.Length);
        Assert.Equal(335, animation.BoneTracks.Sum(static track => track.RotationKeys.Length));
        Assert.Equal(33, animation.BoneTracks.Sum(static track => track.TranslationKeys.Length));
        Assert.Empty(animation.CustomKeys);

        var output = Path.Combine(
            Path.GetTempPath(), "nmt-thaw-xen-rig-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exitCode = SkaCommand.Execute(
                clipPath,
                output,
                false,
                skeletonPath,
                null,
                null,
                null,
                skeletonPath,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, exitCode);

            var glbPath = Path.Combine(output, SkaCommand.GetOutputStem(clipPath) + ".glb");
            Assert.True(File.Exists(glbPath));
            Assert.Equal(31_704, new FileInfo(glbPath).Length);

            var model = ModelRoot.Load(glbPath);
            Assert.Empty(model.LogicalMeshes);
            Assert.Empty(model.LogicalSkins);
            Assert.Equal(42, Assert.Single(model.LogicalAnimations).Channels.Count);
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }
        }
    }

    [CorpusFact]
    public void Cli_ExplicitThawXenRigExportsNativeSkinnedAnimatedCharacter()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var skeletonPath = CorpusPath(
            "Compressed", "Worlds", "worldZones", "Z_BH", "z_bh.pak",
            "Ped_Female.ske.xen");
        var clipPath = CorpusPath(
            "Compressed", "Worlds", "worldZones", "Z_BH", "z_bh.pak", "anims",
            "ped_supermodels", "ped_f_walkcycle01.ska.ska.xen");
        var skinPath = CorpusPath(
            "Compressed", "Worlds", "worldZones", "Z_BH", "z_bhped.pak", "models",
            "peds", "ped_mindy", "ped_mindy.skin.skin.xen");
        Assert.SkipWhen(!File.Exists(skeletonPath) || !File.Exists(clipPath)
                                                   || !File.Exists(skinPath),
            "THAW Xbox 360 female skeleton/skin/animation fixtures are not available");

        var output = Path.Combine(
            Path.GetTempPath(), "nmt-thaw-xen-animated-skin-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exitCode = SkaCommand.Execute(
                clipPath,
                output,
                false,
                skeletonPath,
                skinPath,
                null,
                null,
                skeletonPath,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, exitCode);

            var glbPath = Path.Combine(output, SkaCommand.GetOutputStem(clipPath) + ".glb");
            var model = ModelRoot.Load(glbPath);
            Assert.NotEmpty(model.LogicalMeshes);
            Assert.NotEmpty(model.LogicalSkins);
            Assert.All(model.LogicalSkins,
                static skin => Assert.Equal(52, skin.JointsCount));
            Assert.Equal(42, Assert.Single(model.LogicalAnimations).Channels.Count);
            Assert.All(model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives),
                static primitive =>
                {
                    Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
                    Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));
                });
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }
        }
    }

    [CorpusFact]
    public void Cli_LaterXenAndPs3RigsRejectLegacyPs2SkinBeforeExport()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");

        var clipPath = CorpusPath(
            "Compressed", "Worlds", "worldZones", "Z_BH", "z_bh.pak", "anims",
            "ped_supermodels", "ped_f_walkcycle01.ska.ska.xen");
        var skinPath = paths.FindSampleFile(Thps4Ps2Build, "skater_f.skin.ps2");
        var targetSkeletonPaths = new[]
        {
            paths.FindSampleFile(P8X360Build, "human.ske.xen"),
            paths.FindSampleFile(P8Ps3Build, "human.ske.ps3")
        };
        Assert.SkipWhen(!File.Exists(clipPath) || skinPath == null
                                               || targetSkeletonPaths.Any(static path => path == null),
            "THAW Xen clip, later Xen/PS3 rigs, and THPS4 PS2 skin fixtures are not available");

        foreach (var targetSkeletonPath in targetSkeletonPaths)
        {
            var output = Path.Combine(
                Path.GetTempPath(), "nmt-later-rig-legacy-skin-" + Guid.NewGuid().ToString("N"));
            try
            {
                var exitCode = SkaCommand.Execute(
                    clipPath,
                    output,
                    false,
                    targetSkeletonPath,
                    skinPath,
                    null,
                    null,
                    cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(1, exitCode);
                Assert.False(Directory.Exists(output));
            }
            finally
            {
                if (Directory.Exists(output))
                {
                    Directory.Delete(output, true);
                }
            }
        }
    }

    [CorpusFact]
    public void ArchiveCatalog_RealThawXenGlobalRigLoadsAfterDisposal()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var archivePath = paths.FindSampleFile(ThawX360Build, "global_s.pak.xen");
        Assert.SkipWhen(archivePath == null,
            "THAW Xbox 360 global skeleton archive is unavailable");

        SkaAnimationSourceRig sourceRig;
        using (var catalog = ArchiveSourceRigCatalog.Open(
                   archivePath, TestContext.Current.CancellationToken))
        {
            Assert.Equal(10, catalog.Candidates.Count);
            var candidate = Assert.Single(catalog.Candidates, static item =>
                item.Source.EntryName.Equals(
                    "thps7_human.ske.xen", StringComparison.OrdinalIgnoreCase));
            sourceRig = SkaAnimationSourceRig.Load(candidate.Source);
        }

        Assert.Equal(52, sourceRig.BoneCount);
        Assert.Equal(52, sourceRig.Skeleton.Bones.Length);
    }

    private string CorpusPath(params string[] parts)
    {
        return Path.Combine([paths.SampleBuildsDir!, ThawX360Build, .. parts]);
    }

    private string BuildCorpusPath(string build, params string[] parts)
    {
        return Path.Combine([paths.SampleBuildsDir!, build, .. parts]);
    }

    private void AssertP8NativeAnimatedSkin(
        string build,
        string[] skinParts,
        string[] targetRigParts,
        string[] sourceRigParts,
        string[] clipParts)
    {
        var skinPath = BuildCorpusPath(build, skinParts);
        var targetRigPath = BuildCorpusPath(build, targetRigParts);
        var sourceRigPath = BuildCorpusPath(build, sourceRigParts);
        var clipPath = BuildCorpusPath(build, clipParts);
        Assert.SkipWhen(
            !File.Exists(skinPath) || !File.Exists(targetRigPath)
                                   || !File.Exists(sourceRigPath) || !File.Exists(clipPath),
            $"P8 native animated Pro Hawk fixtures are unavailable for {build}");

        var output = Path.Combine(
            Path.GetTempPath(), "nmt-p8-pro-hawk-animated-" + Guid.NewGuid().ToString("N"));
        try
        {
            var exitCode = SkaCommand.Execute(
                clipPath,
                output,
                false,
                targetRigPath,
                skinPath,
                null,
                null,
                sourceRigPath,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, exitCode);

            var glbPath = Path.Combine(output, "human_default.glb");
            Assert.True(File.Exists(glbPath));
            var model = ModelRoot.Load(glbPath);
            Assert.NotEmpty(model.LogicalMeshes);
            Assert.NotEmpty(model.LogicalSkins);
            Assert.All(model.LogicalSkins, static skin => Assert.Equal(101, skin.JointsCount));
            Assert.Equal(200, Assert.Single(model.LogicalAnimations).Channels.Count);
            Assert.All(model.LogicalMeshes.SelectMany(static mesh => mesh.Primitives),
                static primitive =>
                {
                    Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
                    Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));
                });
        }
        finally
        {
            if (Directory.Exists(output))
            {
                Directory.Delete(output, true);
            }
        }
    }

    private static void AssertFinite(Vector3 value)
    {
        Assert.True(float.IsFinite(value.X));
        Assert.True(float.IsFinite(value.Y));
        Assert.True(float.IsFinite(value.Z));
    }

    private static void AssertFinite(Quaternion value)
    {
        Assert.True(float.IsFinite(value.X));
        Assert.True(float.IsFinite(value.Y));
        Assert.True(float.IsFinite(value.Z));
        Assert.True(float.IsFinite(value.W));
    }

    private static void AssertFinite(Matrix4x4 value)
    {
        Assert.True(float.IsFinite(value.M11) && float.IsFinite(value.M12) &&
                    float.IsFinite(value.M13) && float.IsFinite(value.M14));
        Assert.True(float.IsFinite(value.M21) && float.IsFinite(value.M22) &&
                    float.IsFinite(value.M23) && float.IsFinite(value.M24));
        Assert.True(float.IsFinite(value.M31) && float.IsFinite(value.M32) &&
                    float.IsFinite(value.M33) && float.IsFinite(value.M34));
        Assert.True(float.IsFinite(value.M41) && float.IsFinite(value.M42) &&
                    float.IsFinite(value.M43) && float.IsFinite(value.M44));
    }
}