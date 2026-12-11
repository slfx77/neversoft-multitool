using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats.Animation;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Settings;
using NeversoftMultitool.Tests.Core.Formats;
using Slfx77.Multitool.Media.Processes;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Exercises the real command schema, platform boundary and publication/retirement reporting without a GPU or UI.</summary>
public sealed class MeshRenderCommandTests
{
    /// <summary>Optional collision availability cannot reject an otherwise admitted placed map; required rebuilds stay refused.</summary>
    /// <param name="placed">Whether the original is a placed DDM.</param>
    /// <param name="worldzone">Whether worldzone rebuilding is required.</param>
    /// <param name="objects">Whether an unsupported level-object companion requires rebuilding.</param>
    /// <param name="skeleton">Whether explicit skeleton selection is required.</param>
    /// <param name="collision">Whether an optional collision overlay exists.</param>
    /// <param name="refused">Whether native preparation must refuse the entry.</param>
    [Theory]
    [InlineData(true, false, false, false, true, false)]
    [InlineData(true, false, false, false, false, false)]
    [InlineData(false, false, false, false, true, true)]
    [InlineData(true, true, false, false, true, true)]
    [InlineData(true, false, true, false, true, true)]
    [InlineData(true, false, false, true, true, true)]
    [InlineData(false, false, true, false, false, true)]
    [InlineData(false, false, false, false, false, false)]
    public void NativePreparation_PreservesRequiredRebuildsAndAllowsUnrequestedPlacedCollision(
        bool placed, bool worldzone, bool objects, bool skeleton, bool collision, bool refused)
    {
        Assert.Equal(refused, MeshGuiRenderPolicy.RequiresNativeCaptureRebuild(
            placed, worldzone, objects, skeleton, collision));
        // Existing GUI export reuse still rebuilds for available overlay settings.
        if (collision)
        {
            Assert.True(MeshGuiRenderPolicy.RequiresEntryRebuild(worldzone, objects, skeleton, collision));
        }
    }

    [Fact]
    public async Task Help_DescribesNativeScopeAndAllOptionsWithoutInvokingCapture()
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        // Help is inherited from the application's RootCommand, as in the actual executable.
        var root = Program.BuildRootCommand();
        var command = root.Subcommands.Single(static candidate => candidate.Name == "mesh-render");
        command.SetAction((_, _) => Task.FromException<int>(new InvalidOperationException("Capture must not run.")));
        var parsed = root.Parse(["mesh-render", "--help"]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = output,
            EnableDefaultExceptionHandler = false
        },
            TestContext.Current.CancellationToken));
        var help = output.ToString();
        Assert.Contains("Windows only", help, StringComparison.Ordinal);
        Assert.Contains("no GLB", help, StringComparison.Ordinal);
        foreach (var option in new[] { "--entry", "--output", "--size", "--azimuth", "--elevation", "--preset", "--tex", "--ddx", "--textures", "--animation", "--skater", "--time" })
        {
            Assert.Contains(option, help, StringComparison.Ordinal);
        }
        Assert.NotEmpty(root.Parse(["mesh-render"]).Errors);
        Assert.NotEmpty(root.Parse(["mesh-render", "original.psx", "--time", "not-a-number"]).Errors);
    }

    [Fact]
    public async Task PortableAction_ReturnsExplicitUnsupportedBeforeOpeningInputsOrCreatingOutputs()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = MeshRenderCommand.Create(null, output).Parse(["missing.ddm", "-o", fixture.Output]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(2, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken));
        Assert.Contains(MeshRenderCommand.UnsupportedPlatformMessage, output.ToString(), StringComparison.Ordinal);
        Assert.False(Directory.Exists(fixture.Output));
    }

    [Fact]
    public async Task RegisteredPortableCommand_ReturnsUnsupportedWithoutNativeInitialization()
    {
        // This suite references the portable net10.0 application, including when the tests run on Windows.
        using var fixture = new Fixture();
        var parsed = Program.BuildRootCommand().Parse(["mesh-render", fixture.Input, "-o", fixture.Output]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(2, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(fixture.Output));
    }

    [Fact]
    public async Task Command_ForwardsOriginalCompanionPathsAndNativeViewOptions()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        MeshRenderOptions? received = null;
        CancellationToken receivedToken = default;
        var command = MeshRenderCommand.Create((options, publish, token) =>
        {
            received = options;
            receivedToken = token;
            publish(Path.Combine(fixture.Output, "original_front.png"));
            return Task.CompletedTask;
        }, output);
        var parsed = command.Parse([fixture.Input, "-o", fixture.Output, "--size", "1024", "--azimuth=-25",
            "--elevation", "45", "--preset", "object-review", "--tex", fixture.Root,
            "--ddx", fixture.Root, "--textures", fixture.Root]);
        Assert.Empty(parsed.Errors);
        using var cancellation = new CancellationTokenSource();
        Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, cancellation.Token));
        Assert.NotNull(received);
        Assert.Equal(fixture.Input, received.Input);
        Assert.Null(received.EntryPath);
        Assert.Equal(fixture.Output, received.Output);
        Assert.Equal(1024, received.Size);
        Assert.Equal(-25, received.Azimuth);
        Assert.Equal(45, received.Elevation);
        Assert.True(received.ObjectReview);
        Assert.Equal(fixture.Root, received.TexturePath);
        Assert.Equal(fixture.Root, received.DdxPath);
        Assert.Equal(fixture.Root, received.DdmTexturePath);
        Assert.True(receivedToken.CanBeCanceled);
        Assert.Contains("1 PNG image(s) rendered", output.ToString(), StringComparison.Ordinal);
    }

    /// <summary>The public command forwards an exact member and reads its real archive-local companion before publication.</summary>
    /// <returns>Completion after command-owned selection and its source retire.</returns>
    [Fact]
    public async Task ArchiveMemberAndLocalCompanionReachTheCaptureOperation()
    {
        var (path, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(
            ("other/model.ddm", [9]), ("models/model.ddm", [2, 3]),
            ("other/model.psx", [4]), ("models/model.psx", [5, 6]));
        try
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var destination = Path.Combine(directory, "renders");
            var command = MeshRenderCommand.Create(async (options, publish, token) =>
            {
                Assert.Equal(path, options.Input);
                Assert.Null(options.Azimuth);
                Assert.Equal(@"models\model.ddm", options.EntryPath);
                await using var input = MeshRenderArchiveInput.Open(options.Input, options.EntryPath!, ExploreStrings.Create(), token);
                Assert.Equal(new byte[] { 2, 3 }, input.Source.ReadBytes());
                Assert.Equal(new byte[] { 5, 6 }, input.Source.TryReadCompanion("model.psx"));
                Assert.False(Directory.Exists(destination));
                publish(Path.Combine(destination, "model.png"));
            }, output);
            var parsed = command.Parse([path, "--entry", @"models\model.ddm", "-o", destination]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            Assert.Contains("1 PNG image(s) rendered", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Missing and ambiguous members fail without calling the publication callback or creating an output directory.</summary>
    /// <param name="entryPath">An absent full path or a duplicated original path.</param>
    /// <returns>Completion after rejected selection retires the real archive reader.</returns>
    [Theory]
    [InlineData("model.ddm")]
    [InlineData("models/model.ddm")]
    public async Task RejectedArchiveMemberReportsFailureBeforePublication(string entryPath)
    {
        var (path, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(
            ("models/model.ddm", [1]), ("models/model.ddm", [2]));
        try
        {
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var destination = Path.Combine(directory, "renders");
            var command = MeshRenderCommand.Create(async (options, publish, token) =>
            {
                await using var input = MeshRenderArchiveInput.Open(options.Input, options.EntryPath!, ExploreStrings.Create(), token);
                publish("unexpected.png");
            }, output);
            var parsed = command.Parse([path, "--entry", entryPath, "-o", destination]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(1, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            Assert.Contains("after 0 completed PNG", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("unexpected.png", output.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(destination));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("--entry", "../model.ddm")]
    [InlineData("--entry", "/model.ddm")]
    [InlineData("--entry", " ")]
    [InlineData("--size", "15")]
    [InlineData("--size", "4097")]
    [InlineData("--azimuth", "NaN")]
    [InlineData("--elevation", "Infinity")]
    [InlineData("--preset", "unknown")]
    [InlineData("--tex", "missing-texture-file")]
    [InlineData("--animation", "missing-animation-file")]
    [InlineData("--skater", "hawk")]
    [InlineData("--time", "0")]
    [InlineData("--time", "NaN")]
    public async Task InvalidOptions_DoNotInvokeCapture(string option, string value)
    {
        using var fixture = new Fixture();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var invoked = false;
        var command = MeshRenderCommand.Create((_, _, _) =>
        {
            invoked = true;
            return Task.CompletedTask;
        }, output);
        var parsed = command.Parse([fixture.Input, option, value]);
        var exit = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = output
        },
            TestContext.Current.CancellationToken);
        Assert.NotEqual(0, exit);
        Assert.False(invoked);
        Assert.False(Directory.Exists(fixture.Output));
    }

    [Fact]
    public async Task RosterCommand_ForwardsSkaterAndOptionalPoseOverrides()
    {
        using var fixture = new Fixture();
        var profile = Path.Combine(fixture.Root, "skater_profile.qb");
        File.WriteAllBytes(profile, [1]);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var received = new List<MeshRenderOptions>();
        var command = MeshRenderCommand.Create((options, _, _) =>
        {
            received.Add(options);
            return Task.CompletedTask;
        }, output);
        var requests = new string[][]
        {
            [profile, "--skater", "hawk"],
            [fixture.Input, "--entry", @"scripts\skater_profile.qb", "--skater", "HAWK", "--time", "1.25"],
            [profile, "--skater", "hawk", "--animation", fixture.Input, "--time", "0"]
        };
        foreach (var arguments in requests)
        {
            var parsed = command.Parse(arguments);
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
        }
        Assert.Equal("hawk", received[0].SkaterId);
        Assert.Null(received[0].AnimationPath);
        Assert.Null(received[0].AnimationTimeSeconds);
        Assert.Equal("HAWK", received[1].SkaterId);
        Assert.Equal(1.25f, received[1].AnimationTimeSeconds);
        Assert.Null(received[1].AnimationPath);
        Assert.Equal(fixture.Input, received[2].AnimationPath);
        Assert.Equal(0f, received[2].AnimationTimeSeconds);
    }

    [Theory]
    [InlineData(ThpsPsxRoster.Thps1ExecutableName)]
    [InlineData(ThpsPsxRoster.Thps2ExecutableName)]
    [InlineData(ThpsPsxRoster.Thps3ExecutableName)]
    [InlineData(ThpsPsxRoster.Thps4ExecutableName)]
    public void PlayStationRosterSelectsItsOwnModelAndSelectionClip(string executableName)
    {
        using var fixture = new Fixture();
        var exe = Path.Combine(fixture.Root, executableName);
        File.WriteAllBytes(exe, [1]);
        var selected = fixture.Options with { Input = fixture.Root, SkaterId = "hawk2" };
        MeshRenderCommand.Validate(selected);
        MeshRenderCommand.Validate(selected with { Input = exe, AnimationTimeSeconds = 0.25f });
        Assert.Equal(0f, selected.ResolveRosterPoseTime(1));
        Assert.Equal(0.25f, (selected with { AnimationTimeSeconds = 0.25f }).ResolveRosterPoseTime(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => (selected with { AnimationTimeSeconds = 2 }).ResolveRosterPoseTime(1));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { AnimationPath = fixture.Input }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { EntryPath = "skater_profile.qb" }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { TexturePath = fixture.Input }));
        var other = executableName == ThpsPsxRoster.Thps2ExecutableName
            ? ThpsPsxRoster.Thps3ExecutableName : ThpsPsxRoster.Thps2ExecutableName;
        File.WriteAllBytes(Path.Combine(fixture.Root, other), [1]);
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected));
        MeshRenderCommand.Validate(selected with { Input = exe });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DsRosterCaptureAcceptsTheSelectionPoseFromTheCartridgeOrItsFolder(bool useFolder)
    {
        using var fixture = new Fixture();
        var cartridge = Path.Combine(fixture.Root, "sk8land.nds");
        File.WriteAllBytes(cartridge, []);
        var selected = fixture.Options with { Input = useFolder ? fixture.Root : cartridge, SkaterId = "mullen" };
        MeshRenderCommand.Validate(selected);
        MeshRenderCommand.Validate(selected with { AnimationTimeSeconds = 0 });
        var moving = selected with { AnimationTimeSeconds = 0.25f };
        MeshRenderCommand.Validate(moving);
        Assert.Equal(0.25f, moving.ResolveRosterPoseTime(1));
        Assert.Throws<ArgumentOutOfRangeException>(() => moving.ResolveRosterPoseTime(0.1));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { EntryPath = "skater_profile.qb" }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { AnimationPath = fixture.Input }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { TexturePath = fixture.Input }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DsRosterCaptureDispatchesTheSelectedActionAtZeroSeconds(bool useFolder)
    {
        using var fixture = new Fixture();
        var cartridge = Path.Combine(fixture.Root, "downhill.nds");
        File.WriteAllBytes(cartridge, []);
        var input = useFolder ? fixture.Root : cartridge;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        MeshRenderOptions? captured = null;
        var command = MeshRenderCommand.Create((options, _, _) =>
        {
            captured = options;
            return Task.CompletedTask;
        }, output);
        var parsed = command.Parse([input, "--skater", "hawk", "--nds-animation", "7", "--time", "0"]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken));
        Assert.NotNull(captured);
        Assert.Equal(7, captured.NdsActionIndex);
        Assert.Equal(0f, captured.ResolveRosterPoseTime(1));
        Assert.Equal("hawk_clip_007", captured.GetOutputStem("hawk"));
        Assert.Equal("hawk", (captured with { NdsActionIndex = null }).GetOutputStem("hawk"));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(captured with { SkaterId = null }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(captured with { NdsActionIndex = -1 }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(captured with { AnimationPath = fixture.Input }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(captured with { EntryPath = "gob/main.gob" }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(captured with { LevelName = "Machu Picchu" }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(captured with { Input = fixture.Input }));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Thps3GbaRosterCaptureSelectsTheRestPoseFromTheCartridgeOrItsFolder(bool useFolder)
    {
        using var fixture = new Fixture();
        var cartridge = Path.Combine(fixture.Root, "thps3.gba");
        var header = new byte[0xB0];
        "AT3E"u8.CopyTo(header.AsSpan(0xAC));
        File.WriteAllBytes(cartridge, header);
        var selected = fixture.Options with { Input = useFolder ? fixture.Root : cartridge, SkaterId = "11_elissa_steamer" };

        MeshRenderCommand.Validate(selected);
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { AnimationTimeSeconds = 0 }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { EntryPath = "models/other.chr.gba" }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("../hawk")]
    [InlineData("CON")]
    [InlineData("a?b")]
    public void RosterCommand_RejectsUnsafeOutputStems(string id)
    {
        using var fixture = new Fixture();
        var options = fixture.Options with { EntryPath = "scripts/skater_profile.qb", SkaterId = id };
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options));
    }

    [Fact]
    public void SelectedSkater_SamplesTheGameplayIdleAndChecksTheChosenClipsDuration()
    {
        using var fixture = new Fixture();
        var roster = fixture.Options with { SkaterId = "hawk" };
        var explicitClip = roster with { AnimationPath = "gameplay.ska" };
        Assert.Equal((float)DffPs2SkinSceneAdapter.SkaterIdleThumbnailSeconds, roster.ResolveDffPoseTime(2));
        Assert.Equal(0f, explicitClip.ResolveDffPoseTime(2));
        Assert.Equal(2f, (roster with { AnimationTimeSeconds = 2 }).ResolveDffPoseTime(2));
        Assert.Throws<ArgumentOutOfRangeException>(() => (explicitClip with { AnimationTimeSeconds = 3 }).ResolveDffPoseTime(2));
    }

    [Fact]
    public void RosterCommand_RejectsTextureOverridesAndInvalidPoseTime()
    {
        using var fixture = new Fixture();
        var options = fixture.Options with { EntryPath = "scripts/skater_profile.qb", SkaterId = "hawk" };
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { DdmTexturePath = fixture.Root }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(options with { AnimationTimeSeconds = -1 }));
    }

    [Fact]
    public async Task Command_ForwardsExplicitAnimationAndTimeWithoutChangingStaticDefaults()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        MeshRenderOptions? received = null;
        var command = MeshRenderCommand.Create((options, _, _) =>
        {
            received = options;
            return Task.CompletedTask;
        }, output);
        var result = command.Parse([fixture.Input, "--animation", fixture.Input, "--time", "0.8"]);
        Assert.Empty(result.Errors);
        Assert.Equal(0, await result.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken));
        Assert.NotNull(received);
        Assert.Equal(fixture.Input, received.AnimationPath);
        Assert.Equal(0.8f, received.AnimationTimeSeconds);
        Assert.Null(fixture.Options.AnimationPath);
        Assert.Null(fixture.Options.AnimationTimeSeconds);
        foreach (var time in new[] { float.NaN, float.PositiveInfinity, -0.1f })
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(fixture.Options with
            {
                AnimationPath = fixture.Input,
                AnimationTimeSeconds = time
            }));
    }

    [Fact]
    public async Task Cancellation_DoesNotInvokeCaptureOrCreateOutput()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MeshRenderCommand.ExecuteAsync(fixture.Options,
            (_, _, _) => throw new InvalidOperationException("Capture must not run."), output, new CancellationToken(true)));
        Assert.False(Directory.Exists(fixture.Output));
    }

    [Fact]
    public async Task CaptureFailure_ReportsCompletedOutputsAndRetiresMarkedInputBeforeReturningFailure()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var retained = new Retirement(false);
        var failure = new IOException("second view failed");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = retained;
        Assert.Equal(1, await MeshRenderCommand.ExecuteAsync(fixture.Options, (_, publish, _) =>
        {
            publish("first.png");
            return Task.FromException(failure);
        }, output, TestContext.Current.CancellationToken));
        Assert.Equal(1, retained.Attempts);
        Assert.Contains("after 1 completed PNG", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("second view failed", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task FailedRetirement_PreservesOriginalFailureAndCommandOwnerForRetry()
    {
        using var fixture = new Fixture();
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var retained = new Retirement(true);
        var failure = new IOException("capture failed");
        failure.Data[StreamingMediaProcess.RetirementDataKey] = retained;
        var actual = await Assert.ThrowsAsync<IOException>(() => MeshRenderCommand.ExecuteAsync(fixture.Options,
            (_, _, _) => Task.FromException(failure), output, TestContext.Current.CancellationToken));
        Assert.Same(failure, actual);
        Assert.True(MeshExportCliOptions.HasPendingRetirement(actual));
        Assert.Equal(1, retained.Attempts);
    }

    private sealed class Retirement(bool fail) : IAsyncDisposable
    {
        internal int Attempts { get; private set; }
        public ValueTask DisposeAsync()
        {
            Attempts++;
            return fail ? ValueTask.FromException(new IOException("retirement failed")) : ValueTask.CompletedTask;
        }
    }

    [Theory]
    [InlineData(".nds", "Alcatraz", false)]
    [InlineData(".nds", "Alcatraz", true)]
    [InlineData(".gba", "Hangar", false)]
    [InlineData(".gba", "9", false)]
    public async Task NamedParkSelectorUsesACartridgeAndExcludesFileOrSkaterSelection(string extension, string park,
        bool folder)
    {
        using var fixture = new Fixture();
        var cart = Path.ChangeExtension(fixture.Input, extension);
        File.WriteAllBytes(cart, [0]);
        var input = folder ? fixture.Root : cart;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        MeshRenderOptions? selected = null;
        var command = MeshRenderCommand.Create((options, _, _) =>
        {
            selected = options;
            return Task.CompletedTask;
        }, output);
        var parsed = command.Parse([input, "--level", park]);
        Assert.Empty(parsed.Errors);
        Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken));
        Assert.NotNull(selected);
        Assert.Equal(input, selected.Input);
        Assert.Equal(park, selected.LevelName);
        Assert.True(selected.IncludeLevelObjects);
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { EntryPath = "pieces/one.bin" }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { Input = fixture.Input }));
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { SkaterId = "hawk" }));
        if (extension == ".gba")
        {
            Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { IncludeLevelObjects = false }));
            return;
        }
        var terrain = command.Parse([input, "--level", park, "--no-level-objects"]);
        Assert.Empty(terrain.Errors);
        Assert.Equal(0, await terrain.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken));
        Assert.False(selected.IncludeLevelObjects);
        Assert.Throws<ArgumentException>(() => MeshRenderCommand.Validate(selected with { LevelName = null }));
    }

    [Theory]
    [InlineData("THUG.gba", "0", "0_level.lvl.gba", "THUG_0_level")]
    [InlineData("THPS4.GBA", "level0", "0_level.lvl.gba", "THPS4_0_level")]
    [InlineData("THUG.gba", null, "0_level.lvl.gba", "0_level")]
    [InlineData("Sk8land.nds", "Alcatraz", "Level_Alcatraz", "Level_Alcatraz")]
    public void OutputStemQualifiesOnlyNamedGbaParks(string file, string? level, string sourceName, string expected)
    {
        var input = Path.Combine("games", file);
        var options = new MeshRenderOptions(input, null, 256, null, 10, null, null, null, null)
        {
            LevelName = level,
            EntryPath = level is null ? $"levels/{sourceName}" : null
        };
        Assert.Equal(expected, options.GetOutputStem(sourceName));
    }

    private sealed class Fixture : IDisposable
    {
        internal string Root { get; } = Path.Combine(Path.GetTempPath(), "NmtMeshRenderTests-" + Guid.NewGuid().ToString("N"));
        internal string Input => Path.Combine(Root, "original.ddm");
        internal string Output => Path.Combine(Root, "output");
        internal MeshRenderOptions Options => new(Input, Output, 512, -90, 10, null, null, null, null);

        internal Fixture()
        {
            Directory.CreateDirectory(Root);
            File.WriteAllBytes(Input, [1]);
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
