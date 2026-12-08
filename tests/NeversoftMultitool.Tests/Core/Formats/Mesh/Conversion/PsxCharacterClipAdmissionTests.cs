// SPDX-License-Identifier: 0BSD

using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using Slfx77.Multitool.Core.Models;
using NmtModelDocument = NeversoftMultitool.Core.Formats.Mesh.Conversion.ModelDocument;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks that a PlayStation figure plays its own clips in the native view, as whole frames, and that only the limbs
///     NMT rebuilds for the game's run-time ones are left out, by name.
/// </summary>
public sealed class PsxCharacterClipAdmissionTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";

    /// <summary>A clip from the figure's own bank plays one whole frame per 30 Hz tick, lit as the game lights it.</summary>
    /// <param name="stem">The figure file's name without its extension.</param>
    /// <param name="unlit">Whether the game draws the figure unlit; null where the test does not pin it.</param>
    [Theory]
    [InlineData("henchman", true)] // compressed 0x2C clips; no lit face, so the viewer draws it unlit
    [InlineData("carnage", null)] // matrix 0x2A clips
    [InlineData("blackcat", false)] // has a lit face
    public void AFigurePlaysItsOwnClipAsWholeFrames(string stem, bool? unlit)
    {
        var token = TestContext.Current.CancellationToken;
        var document = ParseWithOwnClip(stem, out var path, out var frames);

        Assert.True(PsxCharacterClipAdmission.TryAdaptClips(document, path, Path.GetFileName(path), out var scene,
            out var notDrawn, out var reason, token), reason);

        Assert.Empty(notDrawn);
        var clip = Assert.Single(scene.Animations);
        Assert.Equal(frames / 30f, clip.DurationSeconds);
        Assert.NotEmpty(clip.TransformTracks);
        Assert.All(clip.TransformTracks, static track => Assert.Equal(SceneInterpolation.Step, track.Interpolation));
        if (unlit is { } expected)
        {
            Assert.All(scene.Materials, material => Assert.Equal(expected, material.Unlit));
        }
    }

    /// <summary>
    ///     Doctor Octopus's tentacles and Scorpion's tail are built by the game at run time; NMT's tube is its own, so the
    ///     native view leaves the rebuilt parts out and names them, and draws every authored part.
    /// </summary>
    /// <param name="stem">The figure file's name without its extension.</param>
    [Theory]
    [InlineData("docock")]
    [InlineData("scorpion")]
    public void RebuiltLimbsAreLeftOutAndNamed(string stem)
    {
        var token = TestContext.Current.CancellationToken;
        var document = ParseWithOwnClip(stem, out var path, out _);
        var parts = document.Meshes[0].Primitives;
        Assert.Contains(parts, static part =>
            part.NativeMetadata is [PsxGeneratedAppendageMetadata { Part: PsxGeneratedAppendagePart.Tube }]);

        Assert.True(PsxCharacterClipAdmission.TryAdaptClips(document, path, Path.GetFileName(path), out var scene,
            out var notDrawn, out var reason, token), reason);

        Assert.Contains(new PsxGeneratedAppendageMetadata(PsxGeneratedAppendagePart.Tube).NotDrawnName, notDrawn);
        var authored = parts.Where(static part => part.NativeMetadata.Count == 0).Select(static part => part.Name)
            .ToHashSet(StringComparer.Ordinal);
        var drawn = scene.Meshes.SelectMany(static mesh => mesh.Primitives).Select(static primitive => primitive.Name)
            .ToArray();
        Assert.All(drawn, name => Assert.Contains(name.Replace("__stp", "", StringComparison.Ordinal), authored));
        Assert.All(authored, name => Assert.Contains(name, drawn));
    }

    /// <summary>The still picture's gates hold: a figure without a clip is refused with a reason.</summary>
    [Fact]
    public void AFigureWithoutAClipIsRefusedWithAReason()
    {
        var found = paths.FindSampleFile(SpiderMan, "henchman.psx");
        Assert.SkipWhen(found is null, $"The original {SpiderMan} disc files are unavailable.");
        var source = new FileSystemAssetSource(found);
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = "henchman",
            SourceKind = ModelSourceKind.Psx,
            CancellationToken = TestContext.Current.CancellationToken
        });

        Assert.False(PsxCharacterClipAdmission.TryAdaptClips(document, found, "henchman.psx", out _, out _,
            out var reason, TestContext.Current.CancellationToken));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    private NmtModelDocument ParseWithOwnClip(string stem, out string path, out int frames)
    {
        var token = TestContext.Current.CancellationToken;
        var found = paths.FindSampleFile(SpiderMan, $"{stem}.psx");
        Assert.SkipWhen(found is null, $"The original {SpiderMan} disc files are unavailable.");
        path = found!;
        var source = new FileSystemAssetSource(path);
        var file = PsxMeshFile.Parse(source.ReadBytes());
        Assert.NotNull(file);
        var probe = AnimationDiscovery.FindForCharacter(source, file.Objects.Count, token).First(candidate =>
            candidate is { FrameCount: > 1, Source: PsxAnimationSource own } && ReferenceEquals(own.BankSource, source));
        var animation = ((PsxAnimationSource)probe.Source).Decode();
        frames = animation.FrameCount;
        return new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = source,
            FileName = source.EntryName,
            OutputStem = stem,
            SourceKind = ModelSourceKind.Psx,
            PsxAnimationOptions = new PsxAnimationOptions(),
            PsxAnimationClips = [new PsxAnimationClip(probe.DisplayName, animation)],
            CancellationToken = token
        });
    }
}
