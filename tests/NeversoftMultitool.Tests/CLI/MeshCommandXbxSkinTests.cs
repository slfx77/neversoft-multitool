using NeversoftMultitool.CLI;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class MeshCommandXbxSkinTests(TestPaths paths)
{
    private const string Thug2XboxBuild =
        "Tony Hawk's Underground 2 (2004-10-4, Xbox - Final)";

    private const string ThawX360Build =
        "Tony Hawk's American Wasteland (2005-10-29, X360 - Final)";

    private const string P8X360Build =
        "Tony Hawk's Project 8 (2006-11-7, X360 - Final)";

    private const string P8Ps3Build =
        "Tony Hawk's Project 8 (2006-10-5, PS3 - Final)";

    private const string PgX360Build =
        "Tony Hawk's Proving Ground (2007-8-30, X360 - Final)";

    [CorpusFact]
    public void MeshCommand_ExplicitSkeleton_WiresXbxSkinWithoutChangingDefault()
    {
        var skinPath = paths.FindSampleFile(Thug2XboxBuild, "Anl_Pigeon.skin.xbx");
        var skeletonPath = paths.FindSampleFile(Thug2XboxBuild, "anl_pigeon.ske.xbx");
        Assert.SkipWhen(skinPath == null || skeletonPath == null,
            "THUG2 Xbox pigeon skin/skeleton fixtures are unavailable");

        using var temp = new TempDirectory();
        var rigidOutput = Path.Combine(temp.Path, "rigid");
        var rigidExitCode = MeshCommand.Create()
            .Parse([skinPath, "--output", rigidOutput])
            .Invoke();
        Assert.Equal(0, rigidExitCode);

        var skinnedOutput = Path.Combine(temp.Path, "skinned");
        var skinnedExitCode = MeshCommand.Create()
            .Parse([skinPath, "--output", skinnedOutput, "--ske", skeletonPath])
            .Invoke();
        Assert.Equal(0, skinnedExitCode);

        var rigid = ReadOnlyGlb(rigidOutput);
        Assert.Empty(rigid.LogicalSkins);

        var skinned = ReadOnlyGlb(skinnedOutput);
        Assert.Equal(4, Assert.Single(skinned.LogicalSkins).JointsCount);
        Assert.Equal(45, skinned.LogicalMeshes
            .SelectMany(mesh => mesh.Primitives)
            .Sum(primitive => primitive.GetTriangleIndices().Count()));
        Assert.Equal(46, skinned.LogicalMeshes
            .SelectMany(mesh => mesh.Primitives)
            .Sum(primitive => primitive.GetVertexAccessor("POSITION").Count));
    }

    [CorpusFact]
    public void MeshCommand_ExactThawXenRigEnablesNativeSkinning()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var skinPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360Build,
            "Compressed", "Worlds", "worldZones", "z_sv2", "z_sv2ped.pak",
            "models", "animals", "anl_pigeon", "anl_pigeon.skin.skin.xen");
        var skeletonPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360Build,
            "Compressed", "Worlds", "worldZones", "z_sv2", "z_sv2.pak",
            "anl_pigeon.ske.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(skeletonPath),
            "THAW Xbox 360 pigeon skin/skeleton fixtures are unavailable");

        using var temp = new TempDirectory();
        var rigidOutput = Path.Combine(temp.Path, "rigid-xen");
        var explicitOutput = Path.Combine(temp.Path, "explicit-xen");
        Assert.Equal(0, MeshCommand.Create()
            .Parse([skinPath, "--output", rigidOutput])
            .Invoke());
        Assert.Equal(0, MeshCommand.Create()
            .Parse([skinPath, "--output", explicitOutput, "--ske", skeletonPath])
            .Invoke());

        var rigidPath = Assert.Single(Directory.GetFiles(
            rigidOutput, "*.glb", SearchOption.AllDirectories));
        var explicitPath = Assert.Single(Directory.GetFiles(
            explicitOutput, "*.glb", SearchOption.AllDirectories));
        Assert.False(File.ReadAllBytes(rigidPath).SequenceEqual(File.ReadAllBytes(explicitPath)));

        var rigid = ModelRoot.Load(rigidPath);
        Assert.Empty(rigid.LogicalSkins);
        var skinned = ModelRoot.Load(explicitPath);
        Assert.Equal(4, Assert.Single(skinned.LogicalSkins).JointsCount);
        Assert.Equal(45, skinned.LogicalMeshes
            .SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.GetTriangleIndices().Count()));
        Assert.Equal(46, skinned.LogicalMeshes
            .SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.GetVertexAccessor("POSITION").Count));
        Assert.All(skinned.LogicalMeshes.SelectMany(static mesh => mesh.Primitives),
            static primitive =>
            {
                Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
                Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));
            });
    }

    [CorpusFact]
    public void MeshCommand_ThawXenSkinRejectsLegacyLaterAndRenamedRigs()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var skinPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360Build,
            "Compressed", "Worlds", "worldZones", "z_sv2", "z_sv2ped.pak",
            "models", "animals", "anl_pigeon", "anl_pigeon.skin.skin.xen");
        var thawSkeletonPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360Build,
            "Compressed", "Worlds", "worldZones", "z_sv2", "z_sv2.pak",
            "anl_pigeon.ske.xen");
        var legacySkeletonPath = paths.FindSampleFile(Thug2XboxBuild, "anl_pigeon.ske.xbx");
        var laterSkeletonPath = Path.Combine(
            paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-11-7, X360 - Final)",
            "DATA", "COMPRESSED", "ZONES", "global.pak", "human.ske.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(thawSkeletonPath)
                                               || legacySkeletonPath == null || !File.Exists(laterSkeletonPath),
            "THAW skin and rejection rigs are unavailable");

        using var temp = new TempDirectory();
        var renamed = Path.Combine(temp.Path, "anl_pigeon.ske");
        File.Copy(thawSkeletonPath, renamed);

        var baseline = ExportOne(skinPath, Path.Combine(temp.Path, "baseline"), null);
        var rejectedSkeletons = new[] { legacySkeletonPath, laterSkeletonPath, renamed };
        for (var i = 0; i < rejectedSkeletons.Length; i++)
        {
            var rejected = rejectedSkeletons[i];
            var output = Path.Combine(temp.Path, $"rejected-{i}");
            var actual = ExportOne(skinPath, output, rejected);
            Assert.Equal(File.ReadAllBytes(baseline), File.ReadAllBytes(actual));
            Assert.Empty(ModelRoot.Load(actual).LogicalSkins);
        }
    }

    [CorpusFact]
    public void MeshCommand_ThawXenRigCannotBindLaterSkinOrMdl()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var thawSkeletonPath = Path.Combine(
            paths.SampleBuildsDir!, ThawX360Build,
            "Compressed", "Worlds", "worldZones", "z_sv2", "z_sv2.pak",
            "anl_pigeon.ske.xen");
        var laterSkinPath = Path.Combine(
            paths.SampleBuildsDir!, "Tony Hawk's Project 8 (2006-11-7, X360 - Final)",
            "DATA", "COMPRESSED", "PAK", "modelviewer.pak", "anl_pigeon.skin.xen");
        var mdlPath = paths.FindSampleFile(ThawX360Build, "baseball_bat.mdl.mdl.xen");
        Assert.SkipWhen(!File.Exists(thawSkeletonPath) || !File.Exists(laterSkinPath)
                                                       || mdlPath == null,
            "Later skin / THAW MDL containment fixtures are unavailable");

        using var temp = new TempDirectory();
        foreach (var mesh in new[] { laterSkinPath, mdlPath })
        {
            var stem = Path.GetFileName(mesh);
            var baseline = ExportOne(mesh, Path.Combine(temp.Path, stem + "-baseline"), null);
            var explicitRig = ExportOne(
                mesh, Path.Combine(temp.Path, stem + "-explicit"), thawSkeletonPath);
            Assert.Equal(File.ReadAllBytes(baseline), File.ReadAllBytes(explicitRig));
            Assert.Empty(ModelRoot.Load(explicitRig).LogicalSkins);
        }
    }

    [CorpusFact]
    public void MeshCommand_ExplicitP8LaterRigEnablesNativeSkinning()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var skinPath = Path.Combine(
            paths.SampleBuildsDir!, P8X360Build,
            "DATA", "COMPRESSED", "PAK", "modelviewer.pak", "anl_pigeon.skin.xen");
        var skeletonPath = Path.Combine(
            paths.SampleBuildsDir!, P8X360Build,
            "DATA", "COMPRESSED", "ZONES", "global.pak", "human.ske.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(skeletonPath),
            "Project 8 Xbox 360 skin/rig fixtures are unavailable");

        using var temp = new TempDirectory();
        var baseline = ExportOne(skinPath, Path.Combine(temp.Path, "p8-rigid"), null);
        var skinnedPath = ExportOne(
            skinPath, Path.Combine(temp.Path, "p8-skinned"), skeletonPath);

        Assert.Empty(ModelRoot.Load(baseline).LogicalSkins);
        var skinned = ModelRoot.Load(skinnedPath);
        Assert.Equal(101, Assert.Single(skinned.LogicalSkins).JointsCount);
        Assert.False(File.ReadAllBytes(baseline).SequenceEqual(File.ReadAllBytes(skinnedPath)));
        Assert.All(skinned.LogicalMeshes.SelectMany(static mesh => mesh.Primitives),
            static primitive =>
            {
                Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
                Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));
            });
    }

    [CorpusFact]
    public void MeshCommand_ExplicitP8Ps3RigEnablesNativeSkinningInItsOwnDomain()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var ps3Root = Path.Combine(
            paths.SampleBuildsDir!, P8Ps3Build, "PS3_GAME", "USRDIR", "DATA");
        var skinPath = Path.Combine(ps3Root, "MODELS", "ANIMALS", "anl_pigeon.skin.ps3");
        var skeletonPath = Path.Combine(
            ps3Root, "ZONES", "global.pak", "anl_pigeon.ske.ps3");
        var xenTwin = Path.Combine(
            paths.SampleBuildsDir!, P8X360Build,
            "DATA", "COMPRESSED", "ZONES", "global.pak", "anl_pigeon.ske.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(skeletonPath)
                                               || !File.Exists(xenTwin),
            "Project 8 PS3 skin/VRAM/rig and Xen rejection fixtures are unavailable");

        using var temp = new TempDirectory();
        var baseline = ExportOne(skinPath, Path.Combine(temp.Path, "p8-ps3-rigid"), null);
        var rejected = ExportOne(
            skinPath, Path.Combine(temp.Path, "p8-ps3-xen-rejected"), xenTwin);
        var accepted = ExportOne(
            skinPath, Path.Combine(temp.Path, "p8-ps3-skinned"), skeletonPath);

        Assert.Equal(File.ReadAllBytes(baseline), File.ReadAllBytes(rejected));
        Assert.Empty(ModelRoot.Load(rejected).LogicalSkins);

        var skinned = ModelRoot.Load(accepted);
        Assert.Equal(8, Assert.Single(skinned.LogicalSkins).JointsCount);
        Assert.Equal(334, skinned.LogicalMeshes
            .SelectMany(static mesh => mesh.Primitives)
            .Sum(static primitive => primitive.GetTriangleIndices().Count()));
        Assert.False(File.ReadAllBytes(baseline).SequenceEqual(File.ReadAllBytes(accepted)));
        Assert.All(skinned.LogicalMeshes.SelectMany(static mesh => mesh.Primitives),
            static primitive =>
            {
                Assert.NotNull(primitive.GetVertexAccessor("JOINTS_0"));
                Assert.NotNull(primitive.GetVertexAccessor("WEIGHTS_0"));
            });
    }

    [CorpusFact]
    public void MeshCommand_PgOutOfRangeCompanionFailsClosedButExplicit105BoneRigBinds()
    {
        Assert.SkipWhen(!paths.HasSampleBuilds, "Sample builds not available");
        var buildRoot = Path.Combine(paths.SampleBuildsDir!, PgX360Build);
        var skinPath = Path.Combine(
            buildRoot, "DATA", "COMPRESSED", "CUTSCENES", "riggerintro_main.pak",
            "cutscene.skin.xen");
        var wrong104 = Path.Combine(
            buildRoot, "DATA", "COMPRESSED", "CUTSCENES", "riggerintro_main.pak",
            "cutscene.ske.xen");
        var compatible105 = Path.Combine(
            buildRoot, "DATA", "COMPRESSED", "CUTSCENES", "c_c1_ntt_intro_main.pak",
            "cutscene.ske.xen");
        Assert.SkipWhen(!File.Exists(skinPath) || !File.Exists(wrong104)
                                               || !File.Exists(compatible105),
            "Proving Ground live out-of-range fixtures are unavailable");

        using var temp = new TempDirectory();
        var baseline = ExportOne(skinPath, Path.Combine(temp.Path, "pg-rigid"), null);
        var rejected = ExportOne(skinPath, Path.Combine(temp.Path, "pg-rejected"), wrong104);
        var inferredDirectory = ExportOne(
            skinPath,
            Path.Combine(temp.Path, "pg-directory"),
            Path.GetDirectoryName(wrong104)!);
        Assert.Equal(File.ReadAllBytes(baseline), File.ReadAllBytes(rejected));
        Assert.Equal(File.ReadAllBytes(baseline), File.ReadAllBytes(inferredDirectory));
        Assert.Empty(ModelRoot.Load(rejected).LogicalSkins);
        Assert.Empty(ModelRoot.Load(inferredDirectory).LogicalSkins);

        var accepted = ExportOne(
            skinPath, Path.Combine(temp.Path, "pg-accepted"), compatible105);
        var skinned = ModelRoot.Load(accepted);
        Assert.Equal(13, skinned.LogicalSkins.Count);
        Assert.All(skinned.LogicalSkins, static skin => Assert.Equal(105, skin.JointsCount));
        Assert.False(File.ReadAllBytes(baseline).SequenceEqual(File.ReadAllBytes(accepted)));
    }

    private static string ExportOne(string mesh, string output, string? skeleton)
    {
        var arguments = new List<string> { mesh, "--output", output };
        if (skeleton != null)
        {
            arguments.Add("--ske");
            arguments.Add(skeleton);
        }

        Assert.Equal(0, MeshCommand.Create().Parse(arguments.ToArray()).Invoke());
        return Assert.Single(Directory.GetFiles(output, "*.glb", SearchOption.AllDirectories));
    }

    private static ModelRoot ReadOnlyGlb(string outputDirectory)
    {
        var path = Assert.Single(Directory.GetFiles(
            outputDirectory, "*.glb", SearchOption.AllDirectories));
        using var stream = File.OpenRead(path);
        return ModelRoot.ReadGLB(stream);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "nmt-xbx-cli-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, true);
            }
        }
    }
}