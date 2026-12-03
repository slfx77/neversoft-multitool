// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using NeversoftMultitool.Core.Formats.Animation;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NgageSkaterExportCommandTests(TestPaths paths)
{
    [CorpusFact]
    public async Task RetailArchiveAndInstallListElevenSkatersAndExportTonysOriginalSelection()
    {
        var archive = NgageStartupFixture.PathToArchive(paths);
        // The preserved import keeps game_data.dz at Contents/system/apps/tonyhawk.
        var build = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(archive)!, "..", "..", "..", ".."));
        string[] expectedRoster =
        [
            "hawk\tTony Hawk", "burnq\tBob Burnquist", "campb\tKareem Campbell",
            "glif\tRune Glifberg", "lasek\tBucky Lasek", "muska\tChad Muska",
            "rowley\tGeoff Rowley", "rynld\tAndrew Reynolds", "steamr\tElissa Steamer",
            "thomas\tJamie Thomas", "fatcop\tOfficer Dick"
        ];
        foreach (var source in new[] { archive, build })
        {
            var roster = await Run(source);
            Assert.Equal(expectedRoster, roster.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries));
        }

        var outputRoot = paths.TestOutputDir ??
                         Path.GetFullPath(Path.Combine(paths.SampleBuildsDir!, "..", "..", "TestOutput"));
        var output = Directory.CreateDirectory(Path.Combine(outputRoot, $"nmt-ngage-skater-{Guid.NewGuid():N}"));
        try
        {
            await Run(archive, "hawk", "--format", "glb", "-o", output.FullName);
            var path = Assert.Single(output.GetFiles("*.glb"));
            Assert.Equal("hawk.glb", path.Name);
            var model = ModelRoot.Load(path.FullName);
            Assert.NotEmpty(model.LogicalImages);
            Assert.Contains(model.LogicalNodes, node => node.Skin is not null && node.Mesh?.Primitives.Count > 0);

            var skin = Assert.Single(model.LogicalSkins);
            Assert.Equal(19, skin.JointsCount);
            var joints = Enumerable.Range(0, skin.JointsCount).Select(i => skin.GetJoint(i).Joint).ToArray();
            // Parent slots from the original N-Gage hawk_fe.psx HIER chunk.
            int[] originalParents = [3, 0, 0, -1, 3, 6, 4, 3, 9, 7, 3, 10, 13, 14, 11, 16, 17, 11, 11];
            Assert.Equal(originalParents, joints.Select(joint =>
                Array.FindIndex(joints, parent => ReferenceEquals(parent, joint.VisualParent))));

            var action = Assert.Single(model.LogicalAnimations);
            Assert.Equal(PsxSkaterSelectPose.ClipName, action.Name);
            Assert.Equal(28f / PsxAnimationBank.DefaultPreviewFps, action.Duration, 5);
            Assert.Contains(action.Channels, channel =>
            {
                if (channel.TargetNodePath != PropertyPath.rotation)
                {
                    return false;
                }
                var keys = channel.GetRotationSampler().GetLinearKeys().ToArray();
                return keys.Select(key => key.Key).SequenceEqual(
                           Enumerable.Range(0, 29).Select(frame => frame / PsxAnimationBank.DefaultPreviewFps)) &&
                       keys.Skip(1).Any(key => MathF.Abs(Quaternion.Dot(keys[0].Value, key.Value)) < 0.9999f);
            });
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    private static async Task<string> Run(params string[] arguments)
    {
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", .. arguments]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var result = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(result == 0, error.ToString());
        return output.ToString();
    }
}
