// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Tests.Helpers;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NdsMeshEntryExportTests(TestPaths paths)
{
    [CorpusFact]
    public async Task MeshExportsOneOriginalSk8landModelWithoutSelectingAClip()
    {
        const string build = "Tony Hawk's American Sk8land (2005-10-1, DS - Final)";
        const string prefix = "nmt-nds-static-entry-";
        const string member = "vvobj/generated/gob/main.gob::a4754788.8568a2d5.geometry.bin";
        var rom = paths.FindSampleFile(build, "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(rom is null, "The original American Sk8land DS cartridge is unavailable.");

        var root = Directory.CreateTempSubdirectory(prefix);
        var output = Path.Combine(root.FullName, "output");
        try
        {
            Assert.Equal(0, await Invoke([rom!, "--entry", member, "--format", "glb", "-o", output]));
            var path = Assert.Single(Directory.EnumerateFiles(output));
            Assert.Equal("a4754788.8568a2d5.glb", Path.GetFileName(path));
            var model = ModelRoot.Load(path);
            Assert.NotEmpty(model.LogicalMeshes);
            Assert.NotEmpty(model.LogicalImages);
            Assert.Empty(model.LogicalSkins);
            Assert.Empty(model.LogicalAnimations);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root.FullName, Path.GetTempPath(), prefix);
        }
    }

    [CorpusFact]
    public async Task MeshSelectsAnOriginalSk8landClipAfterASparseSlot()
    {
        const string build = "Tony Hawk's American Sk8land (2005-10-1, DS - Final)";
        const string prefix = "nmt-nds-sparse-clip-";
        const string member = "vvobj/generated/gob/main.gob::a4754788.9e17dd80.geometry.bin";
        var rom = paths.FindSampleFile(build, "Tony Hawk's American Sk8land (USA).nds");
        Assert.SkipWhen(rom is null, "The original American Sk8land DS cartridge is unavailable.");

        var root = Directory.CreateTempSubdirectory(prefix);
        var output = Path.Combine(root.FullName, "output");
        try
        {
            Assert.Equal(1, await Invoke([rom!, "--entry", member, "--nds-animation", "140",
                "--format", "glb", "-o", output]));
            Assert.False(Directory.Exists(output));

            Assert.Equal(0, await Invoke([rom!, "--entry", member, "--nds-animation", "224",
                "--format", "glb", "-o", output]));
            var model = ModelRoot.Load(Assert.Single(Directory.EnumerateFiles(output)));
            Assert.Equal("anim_224", Assert.Single(model.LogicalAnimations).Name);
            Assert.NotEmpty(model.LogicalImages);
            Assert.NotEmpty(model.LogicalSkins);

            var cartridge = Assert.IsType<ArchiveAssetBackend>(ArchiveAssetBackend.TryOpen(rom!));
            using var cartridgeOwner = cartridge.FileSystem;
            var gobMember = Assert.IsType<ArchiveEntry>(
                cartridge.FindByPath("vvobj/generated/gob/main.gob"));
            var gob = Assert.IsType<ArchiveAssetBackend>(cartridge.TryOpenNested(gobMember,
                TestContext.Current.CancellationToken));
            using var gobOwner = gob.FileSystem;
            var body = Assert.IsType<ArchiveEntry>(
                gob.FindByPath("a4754788.9e17dd80.geometry.bin"));
            var clips = NdsEmbeddedAnimationDiscovery.CreateProbes(new ArchiveAssetSource(gob, body))
                .Select(probe => Assert.IsType<NdsAnimationSource>(probe.Source).ClipIndex).ToArray();
            Assert.Contains(224, clips);
            Assert.DoesNotContain(140, clips);
            var batch = NdsClipSource.Build(gob.FileSystem).ClipsFor(body).Select(clip => clip.Name).ToArray();
            Assert.Contains("anim_224", batch);
            // The CRC for slot 140 belongs to don.animation in the retail GOB.
            Assert.DoesNotContain("anim_140", batch);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root.FullName, Path.GetTempPath(), prefix);
        }
    }

    [CorpusFact]
    public async Task MeshExportsOneOriginalDownhillJamModelAndItsBoundClip()
    {
        const string build = "Tony Hawk's Downhill Jam (2006-10-24, DS - Final)";
        const string prefix = "nmt-nds-animated-entry-";
        const string member = @"vvobj\generated\gob\main.gob::826ED2A2.13D07ECE.geometry.bin";
        var rom = paths.FindSampleFile(build, "Tony Hawk's Downhill Jam (USA).nds");
        Assert.SkipWhen(rom is null, "The original Downhill Jam DS cartridge is unavailable.");

        var root = Directory.CreateTempSubdirectory(prefix);
        var output = Path.Combine(root.FullName, "output");
        try
        {
            Assert.Equal(1, await Invoke([rom!, "--nds-animation", "0", "-o", output]));
            Assert.False(Directory.Exists(output));

            Assert.Equal(0, await Invoke([rom!, "--entry", member, "--nds-animation", "0", "--format", "glb", "-o", output]));
            var path = Assert.Single(Directory.EnumerateFiles(output));
            Assert.Equal("826ed2a2.13d07ece.glb", Path.GetFileName(path));
            var model = ModelRoot.Load(path);
            Assert.Single(model.LogicalSkins);
            var clip = Assert.Single(model.LogicalAnimations);
            Assert.Equal("anim_0", clip.Name);
            Assert.Contains(clip.Channels, channel => channel.TargetNodePath == PropertyPath.translation &&
                                                     channel.GetTranslationSampler().GetLinearKeys().Count() == 121);
            Assert.Equal(6, model.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                .Sum(primitive => primitive.IndexAccessor!.Count));
        }
        finally
        {
            TestDirectoryCleanup.Delete(root.FullName, Path.GetTempPath(), prefix);
        }
    }

    private static Task<int> Invoke(string[] arguments)
    {
        var parsed = MeshCommand.Create().Parse(arguments);
        Assert.Empty(parsed.Errors);
        return parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);
    }
}
