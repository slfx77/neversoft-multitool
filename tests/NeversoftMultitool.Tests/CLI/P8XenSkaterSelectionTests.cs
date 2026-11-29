// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Tests.CLI;

public sealed class P8XenSkaterSelectionTests(TestPaths paths)
{
    private static readonly string[] OutfitIds =
    [
        "hawk", "adams", "burnquist", "dollin", "huston", "margera", "mullen", "rodriguez", "sheckler",
        "song", "vallely", "williams", "barker", "hosoi", "staab", "zombie", "lee"
    ];

    [CorpusFact]
    public async Task OriginalInstallAndExplicitScriptPackageListTheSamePlayableOutfits()
    {
        var (install, package) = Retail();
        var fromInstall = await ListAsync(install);
        var fromPackage = await ListAsync(package);

        Assert.Equal(fromInstall, fromPackage);
        Assert.Equal(OutfitIds, fromInstall.Select(row => row.Split('\t')[0]));
        Assert.Equal("hawk\tTony Hawk", fromInstall[0], ignoreCase: true);
        Assert.Contains(fromInstall, row => row.Equals("huston\tNyjah Huston", StringComparison.OrdinalIgnoreCase));
    }

    [CorpusFact]
    public void SelectedSkaterKeepsHisXboxSourcesWhenTheBorrowedProfileCloses()
    {
        var (install, package) = Retail();
        var token = TestContext.Current.CancellationToken;
        var backend = ArchiveAssetBackend.TryOpen(package);
        Assert.NotNull(backend);
        P8SkaterCatalog.Entry hawk;
        using (backend.FileSystem)
        {
            var catalog = Assert.IsType<P8SkaterCatalog>(P8SkaterCatalog.ReadArchive(backend, token));
            Assert.True(catalog.IsXbox360);
            var profile = Assert.IsType<ArchiveAssetSource>(catalog.ProfileSource);
            Assert.Same(backend, profile.Backend);
            Assert.Contains(profile.Entry, backend.Entries);
            Assert.Equal(0xD5DAC431u, profile.Entry.Crc);
            Assert.Equal(0x2EC015C2u, profile.Entry.PakFullNameChecksum);
            hawk = SkaterMeshCommand.SelectProject8Skater(catalog, "Pro_Hawk");
            Assert.Same(hawk, SkaterMeshCommand.SelectProject8Skater(catalog, "Tony Hawk"));
            Assert.True(hawk.IsXbox360);
            Assert.Null(catalog.FindEntry("custom_story"));
            Assert.NotNull(catalog.FindProfile("custom_story"));
            Assert.Null(catalog.FindProfile("not_a_retail_skater"));
        }

        var expectedModel = Path.Combine(install, "DATA", "COMPRESSED", "MODELS", "SKATER_PRO", "pro_hawk.skin.xen");
        Assert.Equal(expectedModel, hawk.Skin.FileSystemPath, ignoreCase: true);
        Assert.Equal("PedM_Idle00_xx", hawk.IdleName, ignoreCase: true);
        Assert.Contains("global.pak.xen::", hawk.Skeleton.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("global.pak.xen::", hawk.AnimationSkeleton.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("perm_anims.pak.xen::", hawk.Idle.DisplayName, StringComparison.OrdinalIgnoreCase);
        Assert.NotEmpty(hawk.Skeleton.ReadBytes());
        Assert.NotEmpty(hawk.Idle.ReadBytes());
    }

    [Fact]
    public void XboxSkinRequiresItsDeclaredCompressedModelAndSiblingTexture()
    {
        var root = Directory.CreateTempSubdirectory("nmt-p8-xen-selector-");
        try
        {
            var data = root.CreateSubdirectory("DATA");
            const string declared = "models/player/one.skin";
            var source = data.CreateSubdirectory("COMPRESSED/MODELS/PLAYER");
            var outside = data.CreateSubdirectory("MODELS/PLAYER");
            var skin = Path.Combine(source.FullName, "one.skin.xen");
            File.WriteAllBytes(skin, [1]);
            File.WriteAllBytes(Path.Combine(outside.FullName, "one.tex.xen"), [2]);
            Assert.Null(P8SkaterSources.Skin(data.FullName, declared, isXbox360: true));
            File.WriteAllBytes(Path.Combine(source.FullName, "one.tex.xen"), [3]);
            Assert.Equal(skin, P8SkaterSources.Skin(data.FullName, declared, isXbox360: true)?.FileSystemPath);
            Assert.Null(P8SkaterSources.Skin(data.FullName, "models/other/../player/one.skin", isXbox360: true));
        }
        finally
        {
            root.Delete(true);
        }
    }

    private static async Task<string[]> ListAsync(string input)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var parsed = Program.BuildRootCommand().Parse(["mesh", "skater", input]);
        Assert.Empty(parsed.Errors);
        var code = await parsed.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        return output.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private (string Install, string Package) Retail()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Original Project 8 Xbox 360 install unavailable.");
        var install = Path.Combine(paths.SampleBuildsDir,
            paths.ResolveBuildName("Tony Hawk's Project 8 (2006-11-7, X360 - Final)"));
        var package = Path.Combine(install, "DATA", "COMPRESSED", "PAK", "qb.pak.xen");
        Assert.SkipUnless(File.Exists(package), "Original Project 8 Xbox 360 script package unavailable.");
        return (install, package);
    }
}
