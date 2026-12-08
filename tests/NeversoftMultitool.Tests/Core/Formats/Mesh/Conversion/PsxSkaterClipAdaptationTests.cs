// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>Checks that a THPS2 PlayStation skater plays a clip chosen in the Animations panel in the native view.</summary>
public sealed class PsxSkaterClipAdaptationTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";

    /// <summary>
    ///     Hawk plays a clip from his own file or from the shared skater bank as whole frames, while the select screen's
    ///     own adaptation still asks for the character-select clip.
    /// </summary>
    /// <param name="ownBank">Whether the clip comes from hawk2.psx itself rather than a shared bank beside it.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HawkPlaysAPaneClipFromEitherBank(bool ownBank)
    {
        var token = TestContext.Current.CancellationToken;
        var exe = paths.FindSampleFile(Retail, ThpsPsxRoster.Thps2ExecutableName);
        Assert.SkipWhen(exe is null, "The original US THPS2 PlayStation disc is unavailable.");
        var path = Path.Combine(Path.GetDirectoryName(exe)!, "CD", "hawk2.psx");
        var source = new FileSystemAssetSource(path);
        var probe = AnimationDiscovery.FindForCharacter(source, 19, token).FirstOrDefault(candidate =>
            candidate is { MatchesSkeleton: true, FrameCount: > 1, Source: PsxAnimationSource bank } &&
            ReferenceEquals(bank.BankSource, source) == ownBank);
        Assert.SkipWhen(probe is null, ownBank ? "hawk2.psx carries no clip of its own." : "No shared skater bank was found.");
        var animation = ((PsxAnimationSource)probe!.Source).Decode();

        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = "hawk2.psx",
            OutputStem = "hawk",
            SourceKind = ModelSourceKind.Psx,
            PsxAnimationOptions = new PsxAnimationOptions(),
            PsxAnimationClips = [new PsxAnimationClip(probe.DisplayName, animation)],
            CancellationToken = token
        });

        Assert.True(PsxSkaterSceneAdapter.TryAdaptClip(document, path, out var scene, out var reason, token), reason);
        var clip = Assert.Single(scene.Animations);
        Assert.Equal(animation.FrameCount / 30f, clip.DurationSeconds);
        Assert.All(clip.TransformTracks, static track => Assert.Equal(SceneInterpolation.Step, track.Interpolation));
        Assert.False(PsxSkaterSceneAdapter.TryAdapt(document, path, out _, out _, token));
    }
}
