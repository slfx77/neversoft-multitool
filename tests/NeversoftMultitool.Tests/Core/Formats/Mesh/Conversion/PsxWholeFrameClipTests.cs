// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using SharpGLTF.Schema2;
using SceneInterpolation = Slfx77.Multitool.Core.Models.SceneInterpolation;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     PS1 clips are stored as whole frames (owner decision O1, 2026-12-07): Step keys at <c>k / 30</c> and a clip
///     length of <c>N / 30</c>, so the native view, the GLB and the .blend each hold every frame, the last included,
///     for one tick. Each writer states the length from the model document in its own format.
/// </summary>
public sealed class PsxWholeFrameClipTests(TestPaths paths)
{
    private const int Frames = 4;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PlayStationClipHoldsEveryWholeFrameForOneTick(bool withHierarchy)
    {
        // With a hierarchy the translations take the local path; a flat super takes the world-solve path.
        var document = CreateSkinnedDocument();
        PopulateClip(document, withHierarchy, "walk", new PsxAnimationOptions());

        var animation = Assert.Single(document.Animations);
        Assert.NotNull(animation.WholeFrames);
        Assert.Equal(Frames, animation.WholeFrames.FrameCount);
        Assert.Equal(30f, animation.WholeFrames.FramesPerSecond);
        Assert.Equal(Frames / 30f, animation.DurationSeconds);
        Assert.Contains(animation.Channels, static channel => channel.Property == ModelAnimationProperty.Rotation);
        Assert.Contains(animation.Channels, static channel => channel.Property == ModelAnimationProperty.Translation);
        var expectedTimes = Enumerable.Range(0, Frames).Select(static frame => frame / 30f).ToArray();
        Assert.All(animation.Channels, channel =>
        {
            Assert.Equal(ModelAnimationInterpolation.Step, channel.Interpolation);
            Assert.Equal(expectedTimes, channel.Times);
        });
    }

    [Fact]
    public void N64ClipsKeepInterpolatedKeysBecauseThePortsWereNotRead()
    {
        var document = CreateSkinnedDocument();
        PopulateClip(document, true, "walk", new PsxAnimationOptions(FramePlayback: PsxFramePlayback.Interpolated));

        var animation = Assert.Single(document.Animations);
        Assert.Null(animation.WholeFrames);
        Assert.Null(animation.DurationSeconds);
        Assert.All(animation.Channels,
            static channel => Assert.Equal(ModelAnimationInterpolation.Linear, channel.Interpolation));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public void OnlyAClipOfTwoOrMoreFramesStatesAWholeFrameLength(int frames, bool stated)
    {
        var animation = new PsxAnimation
        {
            BoneCount = 1,
            FrameCount = frames,
            Channels = new short[1, PsxAnimation.ChannelsPerBone, frames]
        };

        // A one-frame clip is a still: no writer is given a length to loop.
        Assert.Equal(stated, PsxClipFrames.Describe(animation, new PsxAnimationOptions()) is not null);
    }

    /// <summary>
    ///     Only a file the PlayStation engine plays steps (owner, December 8, 2026: the console ports stay interpolated
    ///     until their playback is read). A file with no executable in reach keeps interpolated keys too: the ports
    ///     read the same PSX files, so it is not known to be a PlayStation file, and the resolver gives it no engine.
    /// </summary>
    /// <param name="executable">What the disc folder holds: a PlayStation boot setup, a port's executable, or nothing.</param>
    /// <param name="expected">The frame rule the file's clips are written with.</param>
    [Theory]
    [InlineData("SYSTEM.CNF", PsxFramePlayback.WholeFrames)]
    [InlineData("1ST_READ.BIN", PsxFramePlayback.Interpolated)]
    [InlineData("default.xbe", PsxFramePlayback.Interpolated)]
    [InlineData("SpideyPC.exe", PsxFramePlayback.Interpolated)]
    [InlineData(null, PsxFramePlayback.Interpolated)]
    public void OnlyAFileThePlayStationEnginePlaysSteps(string? executable, PsxFramePlayback expected)
    {
        var disc = Directory.CreateTempSubdirectory("nmt-frame-rule-");
        try
        {
            WriteExecutable(disc, executable);
            var request = Request(Path.Combine(disc.CreateSubdirectory("CD").FullName, "hawk.psx"),
                token: TestContext.Current.CancellationToken);

            Assert.Equal(expected, PsxClipFrames.ForRequest(new PsxAnimationOptions(), request).FramePlayback);
        }
        finally
        {
            disc.Delete(recursive: true);
        }
    }

    [Fact]
    public void TheNGagePortKeepsInterpolatedKeysEvenBesideAPlayStationExecutable()
    {
        // A member of an N-Gage archive is withdrawn too; NgageSkaterExportCommandTests pins that path through the
        // parser (29 keys and a length of 28/30).
        var disc = Directory.CreateTempSubdirectory("nmt-frame-rule-");
        try
        {
            WriteExecutable(disc, "SYSTEM.CNF");
            var startup = Request(Path.Combine(disc.FullName, "sknyc.psx"), new NgageStartupSelection(1, 0),
                token: TestContext.Current.CancellationToken);

            Assert.Equal(PsxFramePlayback.Interpolated,
                PsxClipFrames.ForRequest(new PsxAnimationOptions(), startup).FramePlayback);
        }
        finally
        {
            disc.Delete(recursive: true);
        }
    }

    /// <summary>
    ///     A figure steps only where its build's frame rule is read: the same Spider-Man figure steps on the PlayStation
    ///     disc and keeps linear keys on the Dreamcast port. Spider-Man 2's PAL image steps the same clip data as the
    ///     NTSC revision at its own rate, about 43.17 frames a second against 30.
    /// </summary>
    /// <param name="build">The sample build.</param>
    /// <param name="file">The figure file's name in that build.</param>
    /// <param name="expected">How every channel of its first own clip is read between keys.</param>
    /// <param name="rate">The whole-frame rate the clip states, or 0 for an interpolated clip, which states none.</param>
    [Theory]
    [InlineData("Spider-Man (2000-9-1, PSX - Final)", "carnage.psx", ModelAnimationInterpolation.Step, 30f)]
    [InlineData("Spider-Man (2001-1-16, DC - Prototype)", "CARNAGE.PSX", ModelAnimationInterpolation.Linear, 0f)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)", "mj.psx", ModelAnimationInterpolation.Step,
        PsxClipFrames.PalClockFramesPerSecond)]
    [InlineData("Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)", "mj.psx", ModelAnimationInterpolation.Step, 30f)]
    public void AFigureStepsOnlyWhereItsFrameRuleIsRead(string build, string file,
        ModelAnimationInterpolation expected, float rate)
    {
        var token = TestContext.Current.CancellationToken;
        var path = paths.FindSampleFile(build, file);
        Assert.SkipWhen(path is null, $"{build} is unavailable.");
        var source = new FileSystemAssetSource(path);
        var psxFile = PsxMeshFile.Parse(source.ReadBytes());
        Assert.NotNull(psxFile);
        var probe = AnimationDiscovery.FindForCharacter(source, psxFile.Objects.Count, token).First(candidate =>
            candidate is { FrameCount: > 1, Source: PsxAnimationSource own } && ReferenceEquals(own.BankSource, source));
        var clip = new PsxAnimationClip(probe.DisplayName, ((PsxAnimationSource)probe.Source).Decode());

        var document = new MeshModelParser().Parse(Request(path, clips: [clip], token: token));

        var animation = Assert.Single(document.Animations);
        Assert.All(animation.Channels, channel => Assert.Equal(expected, channel.Interpolation));
        Assert.Equal(rate, animation.WholeFrames?.FramesPerSecond ?? 0f);
    }

    [Fact]
    public void ThePalImageRateIsTheReadStepPerVblankAtSixtyVblanksASecond()
    {
        // 921/1280 frames a vblank before integer truncation; 12071675/16777216 after it (psx-animation.md).
        Assert.Equal(43.1716, PsxClipFrames.PalClockFramesPerSecond, 3);
    }

    private static void WriteExecutable(DirectoryInfo disc, string? executable)
    {
        if (executable == "SYSTEM.CNF")
        {
            File.WriteAllText(Path.Combine(disc.FullName, executable), "BOOT = cdrom:\\SLUS_000.01;1\r\n");
            File.WriteAllBytes(Path.Combine(disc.FullName, "SLUS_000.01"), []);
        }
        else if (executable is not null)
        {
            File.WriteAllBytes(Path.Combine(disc.FullName, executable), []);
        }
    }

    private static MeshImportRequest Request(string path, NgageStartupSelection? startup = null,
        IReadOnlyList<PsxAnimationClip>? clips = null, CancellationToken token = default)
    {
        return new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = Path.GetFileName(path),
            OutputStem = Path.GetFileNameWithoutExtension(path),
            SourceKind = ModelSourceKind.Psx,
            NgageStartupSelection = startup,
            PsxAnimationOptions = clips is null ? null : new PsxAnimationOptions(),
            PsxAnimationClips = clips,
            CancellationToken = token
        };
    }

    [Fact]
    public void NativeClipStepsAndLastsTheWholeClip()
    {
        var document = CreateSkinnedDocument();
        PopulateClip(document, true, "walk", new PsxAnimationOptions());
        var source = Assert.Single(document.Animations);

        var clip = Assert.Single(PsxV6SceneAdapter.CopyAnimations(document, [[10, 11, 12]],
            TestContext.Current.CancellationToken));

        Assert.Equal(Frames / 30f, clip.DurationSeconds);
        Assert.Equal(source.Channels.Count, clip.TransformTracks.Count);
        foreach (var (channel, track) in source.Channels.Zip(clip.TransformTracks))
        {
            Assert.Equal(SceneInterpolation.Step, track.Interpolation);
            Assert.Equal(channel.Times, track.Times);
            Assert.Equal(channel.Values, track.Values);
        }
    }

    [Fact]
    public void GlbStepsAndHoldsTheLastFrameForOneTick()
    {
        var document = CreateSkinnedDocument();
        PopulateClip(document, true, "walk", new PsxAnimationOptions());
        var source = Assert.Single(document.Animations);
        var storedKeys = source.Channels.Select(static channel => channel.KeyCount).ToArray();

        var (glbBytes, _) = new GltfModelExporter().BuildGlbBytes(document);

        Assert.NotNull(glbBytes);
        using var stream = new MemoryStream(glbBytes, false);
        var animation = Assert.Single(ModelRoot.ReadGLB(stream).LogicalAnimations);
        Assert.Equal(Frames / 30f, animation.Duration, 6);
        Assert.NotEmpty(animation.Channels);
        var writtenTimes = Enumerable.Range(0, Frames + 1).Select(static frame => frame / 30f).ToArray();
        foreach (var channel in animation.Channels)
        {
            if (channel.TargetNodePath == PropertyPath.rotation)
            {
                var sampler = channel.GetRotationSampler();
                Assert.Equal(AnimationInterpolationMode.STEP, sampler.InterpolationMode);
                var keys = sampler.GetLinearKeys().ToArray();
                Assert.Equal(writtenTimes, keys.Select(static key => key.Key));
                Assert.Equal(keys[^2].Value, keys[^1].Value);
            }
            else
            {
                Assert.Equal(PropertyPath.translation, channel.TargetNodePath);
                var sampler = channel.GetTranslationSampler();
                Assert.Equal(AnimationInterpolationMode.STEP, sampler.InterpolationMode);
                var keys = sampler.GetLinearKeys().ToArray();
                Assert.Equal(writtenTimes, keys.Select(static key => key.Key));
                Assert.Equal(keys[^2].Value, keys[^1].Value);
            }
        }

        // The held end key is written into the GLB only; the model document keeps one key per stored frame.
        Assert.Equal(storedKeys, source.Channels.Select(static channel => channel.KeyCount));
    }

    [Fact]
    public void BlendPackageStatesTheTickRateOfWholeFrameClipsOnly()
    {
        var document = CreateSkinnedDocument();
        PopulateClip(document, true, "walk", new PsxAnimationOptions());
        PopulateClip(document, true, "n64_walk", new PsxAnimationOptions(FramePlayback: PsxFramePlayback.Interpolated));

        using var package = new MemoryStream();
        BlendPackageWriter.Write(document, package, "whole_frames.blend");
        package.Position = 0;
        using var archive = new ZipArchive(package, ZipArchiveMode.Read);
        using var manifestStream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(manifestStream);

        var animations = manifest.RootElement.GetProperty("Animations").EnumerateArray().ToArray();
        Assert.Equal(2, animations.Length);
        Assert.Equal(30f, animations[0].GetProperty("FramesPerSecond").GetSingle());
        Assert.All(animations[0].GetProperty("Channels").EnumerateArray(), static channel =>
        {
            Assert.Equal("Step", channel.GetProperty("Interpolation").GetString());
            Assert.Equal(Frames, channel.GetProperty("KeyCount").GetInt32());
        });
        Assert.False(animations[1].TryGetProperty("FramesPerSecond", out _));
        Assert.All(animations[1].GetProperty("Channels").EnumerateArray(),
            static channel => Assert.Equal("Linear", channel.GetProperty("Interpolation").GetString()));
    }

    private static void PopulateClip(ModelDocument document, bool withHierarchy, string name,
        PsxAnimationOptions options)
    {
        PsxAnimationChannelWriter.PopulatePsxAnimations(
            document, BuildPsxFile(withHierarchy), 0, [(name, BuildAnimation())], options);
    }

    /// <summary>Three bones, root to mid to leaf; the root turns about Y and the mid bone moves along X.</summary>
    private static PsxAnimation BuildAnimation()
    {
        const int boneCount = 3;
        var channels = new short[boneCount, PsxAnimation.ChannelsPerBone, Frames];
        for (var frame = 0; frame < Frames; frame++)
        {
            channels[0, 1, frame] = (short)(frame * 128);
            channels[1, 3, frame] = (short)(16 + frame * 16);
        }

        return new PsxAnimation
        {
            BoneCount = boneCount,
            FrameCount = Frames,
            Channels = channels
        };
    }

    private static PsxMeshFile BuildPsxFile(bool withHierarchy)
    {
        List<PsxMeshObject> objects = withHierarchy
            ?
            [
                new PsxMeshObject { ParentIndex = -1 },
                new PsxMeshObject { ParentIndex = 0 },
                new PsxMeshObject { ParentIndex = 1 }
            ]
            : [];
        return new PsxMeshFile
        {
            Version = 4,
            Objects = objects,
            Meshes = [],
            MeshNameHashes = [],
            TextureHashes = [],
            ScaleDivisor = 1f,
            TranslationDivisor = 1f,
            HasHierarchy = withHierarchy
        };
    }

    /// <summary>A triangle skinned to the root of a three-bone chain, so every writer publishes the skeleton.</summary>
    private static ModelDocument CreateSkinnedDocument()
    {
        var document = new ModelDocument { Name = "whole_frames" };
        document.Materials.Add(new RenderMaterial { Name = "mat", BaseColor = Vector4.One });
        var skeleton = new ModelSkeleton { Name = "rig" };
        skeleton.Bones.Add(new ModelBone { Name = "root", ParentIndex = -1 });
        skeleton.Bones.Add(new ModelBone { Name = "mid", ParentIndex = 0 });
        skeleton.Bones.Add(new ModelBone { Name = "leaf", ParentIndex = 1 });
        document.Skeletons.Add(skeleton);

        var mesh = new ModelMesh { Name = "mesh" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "primitive",
            MaterialIndex = 0,
            Vertices =
            [
                new ModelVertex(Vector3.Zero, Vector3.UnitZ, Vector4.One, Vector2.Zero),
                new ModelVertex(Vector3.UnitX, Vector3.UnitZ, Vector4.One, Vector2.UnitX),
                new ModelVertex(Vector3.UnitY, Vector3.UnitZ, Vector4.One, Vector2.UnitY)
            ],
            Indices = [0, 1, 2],
            Skin = new ModelSkinBinding
            {
                SkeletonIndex = 0,
                Influences =
                [
                    ModelBoneInfluences.Single(0),
                    ModelBoneInfluences.Single(0),
                    ModelBoneInfluences.Single(0)
                ]
            }
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "node", MeshIndex = 0 });
        return document;
    }
}
