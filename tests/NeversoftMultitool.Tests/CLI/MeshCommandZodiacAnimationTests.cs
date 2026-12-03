// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.CLI;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class MeshCommandZodiacAnimationTests(TestPaths paths)
{
    [CorpusFact]
    public void ExportsOneSelectedClipFromTheOriginalArchive()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2005-4-5, Zodiac - Final)", "THSL.dat");
        Assert.SkipWhen(path is null, "Retail THPS4 Zodiac archive unavailable.");
        const string prefix = "nmt-zodiac-mesh-";
        var temporary = Directory.CreateTempSubdirectory(prefix);
        try
        {
            var command = MeshCommand.Create();
            Assert.Equal(1, command.Parse([path, "--zodiac-animation", "-1", "-o", temporary.FullName]).Invoke());
            Assert.Equal(1, command.Parse([path, "--zodiac-outfit", "29", "-o", temporary.FullName]).Invoke());
            Assert.Equal(1, command.Parse([path, "--zodiac-animation", "146", "--zodiac-outfit", "36", "-o", temporary.FullName]).Invoke());
            Assert.Empty(temporary.GetFiles());
            Assert.Equal(0, command.Parse([path, "--zodiac-animation", "146", "-o", temporary.FullName]).Invoke());
            var file = Assert.Single(temporary.GetFiles());
            Assert.Equal("zodiac_hawk__anim_146.glb", file.Name);
            var glb = ModelRoot.Load(file.FullName);
            CheckClip(glb);

            Assert.Equal(0, command.Parse([path, "--zodiac-animation", "146", "--zodiac-outfit", "29", "-o",
                temporary.FullName]).Invoke());
            var alternate = ModelRoot.Load(Path.Combine(temporary.FullName, "zodiac_outfit_29__anim_146.glb"));
            CheckClip(alternate);
            Assert.Equal(217, alternate.LogicalMeshes.SelectMany(mesh => mesh.Primitives)
                .Sum(primitive => primitive.GetTriangleIndices().Count()));
            Assert.False(Assert.Single(glb.LogicalImages).Content.Content.Span
                .SequenceEqual(Assert.Single(alternate.LogicalImages).Content.Content.Span));
        }
        finally
        {
            TestDirectoryCleanup.Delete(temporary.FullName, Path.GetTempPath(), prefix);
        }
    }

    private static void CheckClip(ModelRoot model)
    {
        var animation = Assert.Single(model.LogicalAnimations);
        Assert.Equal("anim_146", animation.Name);
        var sampler = Assert.Single(animation.Channels).GetMorphSampler();
        Assert.Equal(AnimationInterpolationMode.STEP, sampler.InterpolationMode);
        Assert.Equal(Enumerable.Range(0, 38).Select(tick => tick / 30f),
            sampler.GetLinearKeys().Select(key => key.Key));
    }
}
