// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks that the flat supers of Apocalypse and the THPS1 prototype (characters without a HIER chunk) draw in the
///     native view: the engine draws part i as model i with pose record i, so they need no hierarchy (owner, December 8,
///     2026: every mesh renders natively).
/// </summary>
public sealed class PsxFlatSuperAdmissionTests(TestPaths paths)
{
    private const string Apocalypse = "Apocalypse (1998-10-13, PSX - Final)";
    private const string Thps1Prototype = "Tony Hawk's Pro Skater (1999-1-4, PSX - Prototype)";

    /// <summary>A still picture shows the first frame of the file's first clip, as the engine has no rest layout.</summary>
    /// <param name="build">The sample build.</param>
    /// <param name="file">The flat super's file name.</param>
    [Theory]
    [InlineData(Apocalypse, "bruce.psx")]
    [InlineData(Thps1Prototype, "hawk.psx")]
    public void AStillPictureShowsTheFirstClip(string build, string file)
    {
        var token = TestContext.Current.CancellationToken;
        var path = paths.FindSampleFile(build, file);
        Assert.SkipWhen(path is null, $"{build} is unavailable.");
        var source = new FileSystemAssetSource(path);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = file,
            OutputStem = Path.GetFileNameWithoutExtension(file),
            SourceKind = ModelSourceKind.Psx,
            PsxStillPose = true,
            CancellationToken = token
        });

        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.False(native.File.HasHierarchy);
        Assert.Single(document.Animations);
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, file, out var scene, out var reason, token),
            reason);
        Assert.Single(scene.Animations);
    }

    /// <summary>
    ///     Apocalypse's tube_obj.psx has stitched references but no animation chunk. Until the game's own path for it is
    ///     read it is drawn as a super: part i as model i, each reference at its source's position (owner, December 8).
    /// </summary>
    [Fact]
    public void TubeObjIsDrawnAsASuperUntilItsPathIsRead()
    {
        var token = TestContext.Current.CancellationToken;
        var path = paths.FindSampleFile(Apocalypse, "tube_obj.psx");
        Assert.SkipWhen(path is null, $"{Apocalypse} is unavailable.");
        var source = new FileSystemAssetSource(path);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = "tube_obj.psx",
            OutputStem = "tube_obj",
            SourceKind = ModelSourceKind.Psx,
            PsxStillPose = true,
            CancellationToken = token
        });

        var native = Assert.IsType<PsxNativeSource>(document.NativeSource);
        Assert.False(native.File.IsSuperModel);
        Assert.True(PsxMeshSemantics.IsUnreadStitchedFigure(native.File));
        Assert.True(PsxMeshSemantics.DrawsAsSuper(native.File));
        // Objects 22 and 23 name each other's meshes in the item table; a super draws part i as model i.
        Assert.Equal(22, PsxMeshSemantics.GetCharacterMeshIndex(native.File, 22));
        Assert.Empty(document.Animations);
        Assert.True(PsxCharacterSceneAdapter.TryAdaptRest(document, path, "tube_obj.psx", out var scene,
            out var reason, token), reason);
        Assert.Empty(scene.Animations);

        // A file with an animation chunk is a super whatever its references; one without references is not a figure.
        var bruce = PsxMeshFile.Parse(File.ReadAllBytes(paths.FindSampleFile(Apocalypse, "bruce.psx")!));
        Assert.NotNull(bruce);
        Assert.False(PsxMeshSemantics.IsUnreadStitchedFigure(bruce));
        Assert.True(PsxMeshSemantics.DrawsAsSuper(bruce));
    }

    /// <summary>A clip from the file's own bank plays as whole frames.</summary>
    [Fact]
    public void BrucePlaysHisOwnClipAsWholeFrames()
    {
        var token = TestContext.Current.CancellationToken;
        var path = paths.FindSampleFile(Apocalypse, "bruce.psx");
        Assert.SkipWhen(path is null, $"{Apocalypse} is unavailable.");
        var source = new FileSystemAssetSource(path);
        var file = PsxMeshFile.Parse(source.ReadBytes());
        Assert.NotNull(file);
        var probe = AnimationDiscovery.FindForCharacter(source, file.Objects.Count, token).First(candidate =>
            candidate is { FrameCount: > 1, Source: PsxAnimationSource own } && ReferenceEquals(own.BankSource, source));
        var animation = ((PsxAnimationSource)probe.Source).Decode();
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = "bruce.psx",
            OutputStem = "bruce",
            SourceKind = ModelSourceKind.Psx,
            PsxAnimationOptions = new PsxAnimationOptions(),
            PsxAnimationClips = [new PsxAnimationClip(probe.DisplayName, animation)],
            CancellationToken = token
        });

        Assert.True(PsxCharacterClipAdmission.TryAdaptClips(document, path, "bruce.psx", out var scene, out _,
            out var reason, token), reason);
        var clip = Assert.Single(scene.Animations);
        Assert.Equal(animation.FrameCount / 30f, clip.DurationSeconds);
        Assert.All(clip.TransformTracks, static track => Assert.Equal(SceneInterpolation.Step, track.Interpolation));
    }
}
