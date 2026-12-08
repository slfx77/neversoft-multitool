// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Qb;

namespace NeversoftMultitool.Tests.CLI;

public sealed class QbGhostCommandTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("ghosts", 42620)]
    [InlineData("ghosts/superghosts", 34420)]
    public async Task OriginalGhostsWithTheSameIdRetainTheirOwnReplayRange(string folder, int replayBytes)
    {
        var input = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"), folder, "Ghost_1059779e");
        Assert.SkipUnless(File.Exists(input), "The retail Downhill Jam Wii ghost fixture is unavailable.");
        var parsed = Program.BuildRootCommand().Parse(["qb", "ghost", input]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        using var exported = JsonDocument.Parse(output.ToString());
        var root = exported.RootElement;
        Assert.Equal("1059779E", root.GetProperty("ghostId").GetString());
        Assert.Equal(71, root.GetProperty("metadataBytes").GetInt32());
        Assert.Equal(212, root.GetProperty("replayOffset").GetInt32());
        Assert.Equal(replayBytes, root.GetProperty("replayBytes").GetInt32());
        Assert.False(root.TryGetProperty("replay", out _));
        Assert.False(root.TryGetProperty("course", out _));
        var metadata = root.GetProperty("metadata").EnumerateArray().ToArray();
        Assert.Equal(8, metadata.Length);
        Assert.Contains(metadata, field => field.TryGetProperty("name", out var name) && name.GetString() == "score");
    }

    [CorpusTheory]
    [InlineData("ghosts", 1065, 10641, "318FB2BE", 0x3E3BBBBC, "46E5FABF", "512135F3", "6B233014", 74)]
    [InlineData("ghosts/superghosts", 860, 8591, "0968725F", 0x3E2AAAAB, "74ABED8A", "1629E8F4", "42FBEFB5", 69)]
    public async Task FramesAndAppearanceStayBoundToTheSelectedOccurrence(string folder, int count, int endTick,
        string firstAnimationChecksum, int secondTimeBits, string creationParams, string targetSkeleton,
        string animationAsset, int clipCount)
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var input = Path.Combine(install, folder, "Ghost_1059779e");
        var package = Path.Combine(install, "pak", "qb.pak.ngc");
        Assert.SkipUnless(File.Exists(input) && File.Exists(package), "The retail Downhill Jam Wii fixtures are unavailable.");
        var parsed = Program.BuildRootCommand().Parse([
            "qb", "ghost", input, "--frames", "--appearance-source", package, "--animation-clips", "--appearance-assets",
            "--sample-times", "0", "0.09166667", "0.09166667"
        ]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        using var exported = JsonDocument.Parse(output.ToString());
        var course = exported.RootElement.GetProperty("course");
        Assert.Equal("resolved", course.GetProperty("status").GetString());
        Assert.Equal("Hong Kong", course.GetProperty("name").GetString());
        Assert.Equal("BAAB09FB", course.GetProperty("loadScriptChecksum").GetString());
        Assert.Equal("worlds/worldzones/z_hk/z_hk.pak.ngc", course.GetProperty("package").GetString(), ignoreCase: true);
        Assert.Equal("253D63E2", course.GetProperty("scene").GetProperty("checksum").GetString());
        Assert.Equal("82FC67B0", course.GetProperty("texture").GetProperty("checksum").GetString());
        var zones = course.GetProperty("reachableZones");
        Assert.Equal(13, zones.GetArrayLength());
        Assert.Equal("Z_HK", zones[0].GetProperty("zone").GetString());
        Assert.Equal(["6A4FE505", "F346B4BF"], zones[0].GetProperty("links")
            .EnumerateArray().Select(static link => link.GetString()));
        Assert.Equal("Z_HK12", zones[12].GetProperty("zone").GetString());
        var replay = exported.RootElement.GetProperty("replay");
        var frames = replay.GetProperty("frames");
        Assert.Equal(count, replay.GetProperty("frameCount").GetInt32());
        Assert.Equal(count, frames.GetArrayLength());
        Assert.Equal(endTick, replay.GetProperty("endTick").GetInt32());
        Assert.Equal(0, frames[0].GetProperty("tick").GetInt32());
        Assert.Equal(firstAnimationChecksum, frames[0].GetProperty("animationChecksum").GetString());
        Assert.Equal(10, frames[1].GetProperty("tick").GetInt32());
        Assert.Equal(secondTimeBits, BitConverter.SingleToInt32Bits(frames[1].GetProperty("timeSeconds").GetSingle()));
        Assert.Equal(endTick - 1, frames[count - 1].GetProperty("tick").GetInt32());
        var rig = replay.GetProperty("animationRig");
        Assert.Equal(creationParams, rig.GetProperty("creationProfile").GetString());
        Assert.Equal(targetSkeleton, rig.GetProperty("targetSkeleton").GetString());
        Assert.Equal("39937D56", rig.GetProperty("referenceSkeleton").GetString());
        Assert.Equal(52, rig.GetProperty("mappedBones").GetInt32());
        Assert.Equal(0.1f, rig.GetProperty("requestedBlendSeconds").GetSingle());
        Assert.Equal(1f, rig.GetProperty("playTimerSeconds").GetSingle());
        var clips = replay.GetProperty("animationClips");
        Assert.Equal(clipCount, clips.GetArrayLength());
        Assert.Equal(firstAnimationChecksum, clips[0].GetProperty("cueChecksum").GetString());
        Assert.Equal(animationAsset, clips[0].GetProperty("assetChecksum").GetString());
        Assert.All(clips.EnumerateArray(), clip =>
        {
            Assert.Equal("resolved", clip.GetProperty("status").GetString());
            Assert.Equal(52, clip.GetProperty("trackCount").GetInt32());
        });
        var appearance = exported.RootElement.GetProperty("appearance").EnumerateArray().ToArray();
        var creation = Assert.Single(appearance, static field => field.GetProperty("key").GetString() == "1E662979");
        Assert.Equal(creationParams, creation.GetProperty("value").GetString());
        var board = Assert.Single(appearance, static field => field.GetProperty("key").GetString() == "6D0B88D5");
        var description = board.GetProperty("value")[0];
        Assert.Equal("desc_id", description.GetProperty("name").GetString());
        Assert.Equal("8DCFF91A", description.GetProperty("value").GetString());

        var assets = exported.RootElement.GetProperty("appearanceAssets");
        var ordinary = folder == "ghosts";
        Assert.Equal(ordinary ? 52 : 62, assets.GetProperty("jointCount").GetInt32());
        Assert.Equal(ordinary ? 17 : 16, assets.GetProperty("textureCount").GetInt32());
        var selectedBody = assets.GetProperty("body");
        Assert.Equal(ordinary ? "96B06EFA" : "CD87974C", selectedBody.GetProperty("descriptorChecksum").GetString());
        Assert.Equal(ordinary ? 4086 : 3318, selectedBody.GetProperty("triangleCount").GetInt32());
        var selectedBoard = assets.GetProperty("board");
        Assert.Equal("8DCFF91A", selectedBoard.GetProperty("descriptorChecksum").GetString());
        Assert.Equal("models/peds/ped_skateboards/goddessofspeed_lowrez.skin.ngc",
            selectedBoard.GetProperty("mesh").GetString(), ignoreCase: true);
        Assert.Equal("models/peds/ped_skateboards/goddessofspeed_lowrez.tex.ngc",
            selectedBoard.GetProperty("texture").GetString(), ignoreCase: true);
        Assert.Equal(206, selectedBoard.GetProperty("triangleCount").GetInt32());
        var samples = replay.GetProperty("samples");
        var initialBounds = samples[0].GetProperty("actorBindBounds");
        Assert.InRange(initialBounds.GetProperty("minimum")[0].GetSingle(), -17310f, -17300f);
        Assert.InRange(initialBounds.GetProperty("maximum")[0].GetSingle(), -17237f, -17229f);
        Assert.Equal(samples[1].GetProperty("timeSeconds").GetSingle(), samples[2].GetProperty("timeSeconds").GetSingle());
        Assert.Equal(2, samples[2].GetProperty("tick").GetInt32());
    }

    [CorpusFact]
    public async Task OriginalSuperghostFrameDeltasAnimateItsBodyAndBoard()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var input = Path.Combine(install, "ghosts", "superghosts", "Ghost_1059779e");
        var package = Path.Combine(install, "pak", "qb.pak.ngc");
        Assert.SkipUnless(File.Exists(input) && File.Exists(package), "The retail Downhill Jam Wii fixtures are unavailable.");
        var command = Program.BuildRootCommand();
        var animated = await Sample("--frame-deltas", "0.016666668", "0.016666668");
        var placed = await Sample("--sample-times", "0");
        Assert.Equal(placed[0].GetProperty("position").GetRawText(), animated[0].GetProperty("position").GetRawText());
        var initialBranch = Assert.Single(animated[0].GetProperty("animationBranches").EnumerateArray());
        Assert.Equal("42FBEFB5", initialBranch.GetProperty("sourceAssetChecksum").GetString());
        Assert.Equal(.012222223f, initialBranch.GetProperty("sampleSeconds").GetSingle());
        var branches = animated[1].GetProperty("animationBranches");
        Assert.Equal(2, branches.GetArrayLength());
        Assert.Equal(0.8333333f, branches[0].GetProperty("retention").GetSingle());
        Assert.Equal(1, branches[1].GetProperty("startTick").GetInt32());
        var posed = animated[0].GetProperty("actorPoseBounds").GetProperty("maximum")[2].GetSingle();
        var bind = placed[0].GetProperty("actorBindBounds").GetProperty("maximum")[2].GetSingle();
        Assert.InRange(MathF.Abs(posed - bind), 30f, 65f);

        async Task<JsonElement> Sample(params string[] timing)
        {
            var parsed = command.Parse(["qb", "ghost", input, "--appearance-source", package, "--appearance-assets", .. timing]);
            Assert.Empty(parsed.Errors);
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            var code = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error },
                TestContext.Current.CancellationToken);
            Assert.True(code == 0, error.ToString());
            using var result = JsonDocument.Parse(output.ToString());
            return result.RootElement.GetProperty("replay").GetProperty("samples").Clone();
        }
    }

    [CorpusFact]
    public async Task MissingOriginalCueRetainsItsIdentityAndReportsTheRetailFallback()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var input = Path.Combine(install, "ghosts", "superghosts", "Ghost_1734b387");
        var package = Path.Combine(install, "pak", "qb.pak.ngc");
        Assert.SkipUnless(File.Exists(input) && File.Exists(package), "The retail Downhill Jam Wii fixtures are unavailable.");
        var parsed = Program.BuildRootCommand().Parse(["qb", "ghost", input, "--appearance-source", package, "--animation-clips"]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        using var exported = JsonDocument.Parse(output.ToString());
        var clips = exported.RootElement.GetProperty("replay").GetProperty("animationClips");
        var missing = Assert.Single(clips.EnumerateArray(),
            static clip => clip.GetProperty("cueChecksum").GetString() == "F5D7B11B");
        Assert.Equal("missing", missing.GetProperty("status").GetString());
        Assert.False(missing.TryGetProperty("package", out _));
        var fallback = exported.RootElement.GetProperty("replay").GetProperty("missingClipFallback");
        Assert.Equal("1CA1FF20", fallback.GetProperty("cueChecksum").GetString());
        Assert.Equal("56357C76", fallback.GetProperty("assetChecksum").GetString());
        Assert.Equal("pak/perm_anims/perm_anims.pak.ngc", fallback.GetProperty("package").GetString());
        Assert.Equal(52, fallback.GetProperty("trackCount").GetInt32());
        Assert.Equal(0.033333335f, fallback.GetProperty("durationSeconds").GetSingle());
    }

    [CorpusFact]
    public async Task SamplesBothOriginalOrientationBranchesAtTheRecordedClock()
    {
        var input = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"), "ghosts", "Ghost_1059779e");
        Assert.SkipUnless(File.Exists(input), "The retail Downhill Jam Wii ghost fixture is unavailable.");
        var parsed = Program.BuildRootCommand().Parse([
            "qb", "ghost", input, "--sample-times", "0", "0.09166667", "0.18333334", "0.36250007", "0.46875006"
        ]);
        Assert.Empty(parsed.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await parsed.InvokeAsync(new InvocationConfiguration { Output = output, Error = error },
            TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        using var exported = JsonDocument.Parse(output.ToString());
        var replay = exported.RootElement.GetProperty("replay");
        Assert.False(replay.TryGetProperty("frames", out _));
        var samples = replay.GetProperty("samples");
        Assert.Equal(5, samples.GetArrayLength());
        Assert.Equal("318FB2BE", samples[0].GetProperty("animationChecksum").GetString());
        Assert.Equal("318FB2BE", samples[1].GetProperty("animationChecksum").GetString());
        Assert.Equal(1, samples[1].GetProperty("tick").GetInt32());
        Assert.Equal(4, samples[4].GetProperty("tick").GetInt32());

        // Independent evaluation with the DOL's angle and basis-row algorithms using the original keys.
        AssertPose(samples[1], new(-17257.8623f, 1575.62378f, -2301.12292f), 10609.37842f,
            new(.70390470f, .00123883f, -.71029335f));
        AssertPose(samples[4], new(-17024.48047f, 1388.68414f, -2069.99432f), 10577.07227f,
            new(.70478104f, -.00188439f, -.70942240f));

        static void AssertPose(JsonElement sample, Vector3 position, float distance, Vector3 xBasis)
        {
            Assert.InRange(Vector3.Distance(position, ReadVector(sample.GetProperty("position"))), 0, .004f);
            Assert.InRange(MathF.Abs(distance - sample.GetProperty("ghostDistance").GetSingle()), 0, .002f);
            Assert.InRange(Vector3.Distance(xBasis, ReadVector(sample.GetProperty("basis").GetProperty("x"))),
                0, .00005f);
        }

        static Vector3 ReadVector(JsonElement value) => new(value[0].GetSingle(), value[1].GetSingle(), value[2].GetSingle());
    }

    [Fact]
    public void PlaybackAdvancesTheCacheOnceAndRetiresAtTheExclusiveTick()
    {
        var keys = new DhjWiiGhostKey[]
        {
            new(0, 0, 0, 0xA0, Vector3.Zero, Vector3.Zero),
            new(10, 1, 10, 0xB0, new Vector3(10, 0, 0), Vector3.Zero),
            new(20, 2, 20, 0xC0, new Vector3(20, 0, 0), Vector3.Zero),
            new(30, 3, 30, 0xD0, new Vector3(30, 0, 0), Vector3.Zero)
        };
        var playback = new DhjWiiGhostPlayback(new DhjWiiGhostReplay(0, 31, 0, keys));
        Assert.True(playback.TryAdvance(0, out var first));
        Assert.Equal(0xA0u, first.AnimationChecksum);
        Assert.True(playback.TryAdvance(2.5f, out var jump));
        Assert.Equal(0xA0u, jump.AnimationChecksum);
        Assert.Equal(10f, jump.Transform.Translation.X);
        Assert.Equal(25f, jump.GhostDistance);
        Assert.True(playback.TryAdvance(2.5f, out var catchUp));
        Assert.Equal(0xB0u, catchUp.AnimationChecksum);
        Assert.Equal(20f, catchUp.Transform.Translation.X);
        Assert.True(playback.TryAdvance(3f, out var terminal));
        Assert.Equal(0xD0u, terminal.AnimationChecksum);
        Assert.Equal(30f, terminal.Transform.Translation.X);
        for (uint tick = 4; tick < 31; tick++)
        {
            Assert.True(playback.TryAdvance(3f, out var repeated));
            Assert.Equal(tick, repeated.Tick);
            Assert.Equal(0u, repeated.AnimationChecksum);
        }
        Assert.False(playback.TryAdvance(3f, out _));
    }

    [Fact]
    public void NativeFrameDispatchPrecedesTimerAdvanceAndFinalTickSuspendsTheTree()
    {
        DhjWiiGhostKey[] keys =
        [
            new(0, 0, 0, 0xA, Vector3.Zero, Vector3.Zero),
            new(1, 0.05f, 0, 0xB, Vector3.Zero, Vector3.Zero),
            new(2, 0.08f, 0, 0, Vector3.Zero, Vector3.Zero),
            new(3, 0.09f, 0, 0xC, Vector3.Zero, Vector3.Zero)
        ];
        var replay = new DhjWiiGhostReplay(0, 4, 0, keys);
        var direct = CreateClip(0xA, 0xFA, 2f);
        var fallback = CreateClip(0x1CA1FF20, 0x56357C76, 1f / 30f);
        var playback = new DhjWiiGhostFramePlayback(replay,
            [direct, new(0xB, 0xFB, null, null, false), CreateClip(0xC, 0xFC, 1f)], fallback);

        Assert.True(playback.TryAdvance(0.03f, out var first));
        var active = Assert.Single(first.AnimationBranches);
        Assert.Equal(0.03f, active.Progress);
        Assert.Equal(0.06f, active.ClipSeconds.GetValueOrDefault());

        Assert.True(playback.TryAdvance(0.03f, out var repeated));
        Assert.Equal(0xAu, repeated.Pose.AnimationChecksum);
        Assert.Equal(2, repeated.AnimationBranches.Count);
        Assert.Equal(0.06f, repeated.AnimationBranches[0].Progress);
        Assert.Equal(0.7f, repeated.AnimationBranches[0].Retention, precision: 5);
        Assert.Equal(1u, repeated.AnimationBranches[1].StartTick);
        Assert.Equal(0.03f, repeated.AnimationBranches[1].Progress);

        Assert.True(playback.TryAdvance(0.04f, out var missing));
        Assert.Equal(0xBu, missing.Pose.AnimationChecksum);
        Assert.Equal(3, missing.AnimationBranches.Count);
        Assert.Equal(fallback, missing.AnimationBranches[2].Source);
        Assert.Equal(0.04f, missing.AnimationBranches[2].Progress);
        Assert.Equal(0.3f, missing.AnimationBranches[0].Retention, precision: 5);
        Assert.Equal(0.6f, missing.AnimationBranches[1].Retention, precision: 5);

        Assert.True(playback.TryAdvance(0.2f, out var last));
        Assert.Equal(3u, last.Pose.Tick);
        Assert.Equal(0xCu, last.Pose.AnimationChecksum);
        Assert.True(last.TreeSuspended);
        Assert.Same(missing.AnimationBranches, last.AnimationBranches);
        Assert.False(playback.TryAdvance(0, out _));

        // Visiting the penultimate bracket first caches the last key without dispatching its cue.
        var bracketedReplay = new DhjWiiGhostReplay(0, 5, 0, [.. keys[..^1], keys[^1] with { Tick = 4 }]);
        var bracketed = new DhjWiiGhostPlayback(bracketedReplay);
        Assert.True(bracketed.TryAdvance(0, out _));
        Assert.True(bracketed.TryAdvance(0.03f, out _));
        Assert.True(bracketed.TryAdvance(0.06f, out _));
        Assert.True(bracketed.TryAdvance(0.085f, out _));
        Assert.True(bracketed.TryAdvance(0.095f, out var cachedLast));
        Assert.Equal(0u, cachedLast.AnimationChecksum);

        static DhjWiiGhostClip CreateClip(uint cue, uint asset, float duration) =>
            new(cue, asset, "original", new SkaAnimation
            {
                Version = 0x28, Flags = 0x06834000, Duration = duration, BoneTracks = []
            }, false);
    }

    [Fact]
    public void NearHalfTurnUsesTheNativePositiveMajorAxis()
    {
        var end = Matrix4x4.CreateRotationZ(-MathF.PI + .001f);
        var midpoint = DhjWiiGhostOrientation.Interpolate(Matrix4x4.Identity, end, .5f);
        Assert.InRange(midpoint.M12, .999f, 1f);
        Assert.Equal(end, DhjWiiGhostOrientation.Interpolate(Matrix4x4.Identity, end, 1f));
    }

    [Fact]
    public void RejectsReplayExtentBeforeReadingTheMetadata()
    {
        var bytes = new byte[DhjWiiGhostFile.FileSize];
        BinaryPrimitives.WriteUInt32BigEndian(bytes, 16);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 32);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(12), DhjWiiGhostFile.FileSize);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20), 71);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(24), 109);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(28), 65520);
        using var stream = new MemoryStream(bytes, writable: false);
        Assert.Throws<InvalidDataException>(() => DhjWiiGhostFile.Read(stream, TestContext.Current.CancellationToken));
        Assert.Equal(32, stream.Position);
    }
}
