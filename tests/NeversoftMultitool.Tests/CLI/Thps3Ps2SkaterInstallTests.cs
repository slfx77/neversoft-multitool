// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Tests.Core.Formats;
using NeversoftMultitool.Tests.Core.Formats.Script;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class Thps3Ps2SkaterInstallTests(TestPaths paths)
{
    private const string Retail = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";

    private static readonly byte[] Thps3ProfileBytes = [1, 2, 3];
    private static readonly byte[] Thps3CompanionBytes = [4, 5];

    [CorpusFact]
    public async Task NamedRosterIsIdenticalAcrossLooseAndPackedInputs()
    {
        var exe = paths.FindSampleFile(Retail, "SLUS_200.13");
        Assert.SkipWhen(exe is null, "The THPS3 PS2 retail disc is unavailable.");
        var root = Path.GetDirectoryName(exe)!;
        var data = Path.Combine(root, "SKATE3");
        var profile = FileSystemAssetSource.FindRelativeFile(data, "scripts/skater_profile.qb");
        var package = FileSystemAssetSource.FindRelativeFile(data, "pre/qb.pre");
        var wad = FileSystemAssetSource.FindRelativeFile(root, "SKATE3.WAD");
        Assert.SkipWhen(profile is null || package is null || wad is null, "The loose and packed roster sources are required.");
        var expected = await Run(profile);
        var rows = expected.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(21, rows.Length);
        Assert.Equal("hawk\tTony Hawk", rows[0]);
        Assert.Equal("eyeball\tNeversoft Eyeball", rows[^1]);
        foreach (var input in new[] { root, data, exe, package, wad })
        {
            Assert.Equal(expected, await Run(input));
        }
    }

    [CorpusFact]
    public async Task SelectedDiscExportsItsTexturedSkinnedOutfitWithTheGameplayIdle()
    {
        var wad = paths.FindSampleFile(Retail, "SKATE3.WAD");
        Assert.SkipWhen(wad is null, "The THPS3 PS2 retail disc is unavailable.");
        var output = Directory.CreateTempSubdirectory("nmt-thps3-disc-skater-");
        try
        {
            await Run(wad, "HAWK", "--format", "glb", "-o", output.FullName);
            var saved = ModelRoot.Load(Path.Combine(output.FullName, "hawk.glb"));
            Assert.Equal(16, saved.LogicalImages.Count);
            Assert.All(saved.LogicalSkins, skin => Assert.Equal(29, skin.JointsCount));
            Assert.NotEmpty(saved.LogicalSkins);
            var idle = Assert.Single(saved.LogicalAnimations);
            Assert.Equal("skater_m_Idle", idle.Name, ignoreCase: true);
            Assert.InRange(idle.Duration, 1.06f, 1.07f);
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }

    /// <summary>Install and disc selectors retain the same profile and companions while allowing an explicit PS2 pose.</summary>
    /// <param name="folder">Selects the installation directory instead of its original WAD.</param>
    /// <param name="explicitAnimation">Supplies the same supported SKA override as an explicit profile request.</param>
    /// <returns>Completion after the capture callback and original archive retirement.</returns>
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Thps3InstallAndDiscReachCaptureWithTheirOriginalProfile(bool folder, bool explicitAnimation)
    {
        var (wad, directory) = CreateThps3Disc(hasProfile: true);
        try
        {
            var source = folder ? directory : wad;
            var animation = Path.Combine(directory, "selected.ska");
            File.WriteAllBytes(animation, [1]);
            var destination = Path.Combine(directory, "renders");
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var called = false;
            var command = MeshRenderCommand.Create((options, publish, token) =>
            {
                called = true;
                Assert.Equal(source, options.Input);
                Assert.Equal("hawk", options.SkaterId);
                Assert.Null(options.EntryPath);
                Assert.Equal(explicitAnimation ? animation : null, options.AnimationPath);
                Assert.Equal(0.25f, options.AnimationTimeSeconds);
                using var installation = Thps3SkaterInstall.TryOpen(options.Input, token);
                Assert.NotNull(installation);
                Assert.Equal(Thps3ProfileBytes, installation.Profile.ReadBytes());
                Assert.Equal(Thps3CompanionBytes, installation.Profile.TryReadCompanion("companion.qb"));
                Assert.False(Directory.Exists(destination));
                publish(Path.Combine(destination, "hawk.png"));
                return Task.CompletedTask;
            }, output);
            var arguments = new List<string> { source, "--skater", "hawk", "--time", "0.25", "-o", destination };
            if (explicitAnimation)
            {
                arguments.AddRange(["--animation", animation]);
            }
            var parsed = command.Parse(arguments.ToArray());
            Assert.Empty(parsed.Errors);
            Assert.Equal(0, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            Assert.True(called);
            Assert.Contains("1 PNG image(s) rendered", output.ToString(), StringComparison.Ordinal);
            using var reopened = new FileStream(wad, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.True(reopened.Length > 0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>A recognized disc without its roster reports a failed capture before any PNG publication.</summary>
    /// <param name="folder">Selects the installation directory instead of its original WAD.</param>
    /// <returns>Completion after the rejected locator has retired its original archive.</returns>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Thps3MissingProfileFailsBeforePublicationAndReleasesDisc(bool folder)
    {
        var (wad, directory) = CreateThps3Disc(hasProfile: false);
        try
        {
            var destination = Path.Combine(directory, "renders");
            using var output = new StringWriter(CultureInfo.InvariantCulture);
            var called = false;
            var command = MeshRenderCommand.Create((options, publish, token) =>
            {
                called = true;
                using var installation = Thps3SkaterInstall.TryOpen(options.Input, token);
                Assert.NotNull(installation);
                publish("unexpected.png");
                return Task.CompletedTask;
            }, output);
            var parsed = command.Parse([folder ? directory : wad, "--skater", "hawk", "-o", destination]);
            Assert.Empty(parsed.Errors);
            Assert.Equal(1, await parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken));
            Assert.True(called);
            Assert.Contains("after 0 completed PNG", output.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain("unexpected.png", output.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(destination));
            using var reopened = new FileStream(wad, FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.True(reopened.Length > 0);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, "scripts/skater_profile.qb", "nmt-archive-entry-v1:00000001")]
    [InlineData(true, "pre/qb.pre/scripts/skater_profile.qb", "nmt-nested-archive-entry-v1:00000001/00000001")]
    public void CaptureIdentityIdentifiesTheExactProfileOnTheSelectedDisc(bool nested, string path, string occurrence)
    {
        var profile = ("scripts/skater_profile.qb", Thps3ProfileBytes);
        var member = nested
            ? ("pre/qb.pre", ScriptSourceScannerFixture.BuildPre(("other.qb", Thps3CompanionBytes), profile))
            : profile;
        var (wad, directory) = WriteDisc(("other.qb", Thps3CompanionBytes), member);
        try
        {
            using var install = Thps3SkaterInstall.TryOpen(wad, TestContext.Current.CancellationToken);
            Assert.NotNull(install);
            var source = Assert.IsType<ArchiveAssetSource>(install.Profile);
            var reference = install.GetReference(source);
            Assert.Equal(new Uri(wad).AbsoluteUri, reference.SourceId);
            Assert.Equal(path, reference.Path);
            Assert.Equal(occurrence, reference.OccurrenceId);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Uses the existing real WAD writer with an original THPS3 disc name and a distinct companion.</summary>
    /// <param name="hasProfile">Whether the archive declares the original roster member.</param>
    /// <returns>The disc path and its exclusively test-owned temporary directory.</returns>
    private static (string Wad, string Directory) CreateThps3Disc(bool hasProfile)
        => WriteDisc((hasProfile ? "scripts/skater_profile.qb" : "scripts/other.qb", Thps3ProfileBytes),
            ("scripts/companion.qb", Thps3CompanionBytes));

    private static (string Wad, string Directory) WriteDisc(params (string Name, byte[] Data)[] files)
    {
        var (path, directory) = ArchiveAssetSourceTests.BuildWadOnDisk(files);
        var wad = Path.Combine(directory, "SKATE3.WAD");
        File.Move(path, wad);
        File.Move(Path.ChangeExtension(path, ".HED"), Path.ChangeExtension(wad, ".HED"));
        return (wad, directory);
    }

    private static async Task<string> Run(params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", .. arguments]);
        Assert.Empty(parsed.Errors);
        var exitCode = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output, Error = error, EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(exitCode == 0, error.ToString());
        return output.ToString();
    }
}
