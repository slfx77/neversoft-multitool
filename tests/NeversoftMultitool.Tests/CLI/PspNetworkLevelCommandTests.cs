// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using SharpGLTF.Schema2;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PspNetworkLevelCommandTests(TestPaths paths)
{
    private const string Remix = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private const string Project8 = "Tony Hawk's Project 8 (2006-10-15, PSP - Final)";

    [CorpusTheory]
    [InlineData(Remix, "datap.wad", "TR_net", "levels/tr/tr_net.psp_level")]
    [InlineData(Project8, "datap/worlds/worldzones/z_ch/z_ch_net.psp_level", "Z_CH_net",
        "worlds/worldzones/z_ch/z_ch_net.psp_level")]
    public async Task ExportsTheSelectedNetworkMainWithItsAuthoredSky(
        string game, string input, string stem, string mainPath)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The PSP retail installation is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(game), "PSP_GAME", "USRDIR", input);
        Assert.SkipUnless(File.Exists(path), $"The original {input} is unavailable.");
        var token = TestContext.Current.CancellationToken;
        var rows = LevelMeshCommand.FindPspParks(path, token, out var archive, includeNetwork: true);
        using (archive?.FileSystem)
        {
            var selected = LevelMeshCommand.SelectPark(rows, stem);
            Assert.True(selected.Network);
            Assert.NotNull(selected.Psp);
            var main = PspRemixParkCatalog.ResolveMain(selected.Psp, token);
            PspLevelSceneSources? composition;
            if (archive is not null)
            {
                var packed = Assert.IsType<ArchiveAssetSource>(main);
                Assert.Same(archive, packed.Backend);
                Assert.Same(packed.Entry, selected.Psp.MainOccurrences[0]);
                Assert.Equal(mainPath, packed.Entry.FullName.Replace('\\', '/'), ignoreCase: true);
                composition = PspRemixParkCatalog.TryResolveScene(packed, token);
            }
            else
            {
                var loose = Assert.IsType<FileSystemAssetSource>(main);
                Assert.Equal(Path.GetFullPath(path), loose.FileSystemPath);
                Assert.Single(rows);
                composition = PspRemixParkCatalog.TryResolveScene(loose, token);
            }
            Assert.NotNull(composition);
            Assert.True(composition.IsNetworkVariant);
            Assert.Same(main, composition.Main);
            Assert.NotNull(composition.ManifestEntry);
            Assert.NotNull(composition.ManifestEntry.SkyName);
            Assert.NotNull(composition.Sky);
            Assert.Equal(composition.ManifestEntry.SkyName + PspLevelFile.Suffix, composition.Sky.EntryName, ignoreCase: true);
            Assert.Equal(selected.Psp.Sky?.DisplayName, composition.Sky.DisplayName);
        }

        var output = Directory.CreateTempSubdirectory("nmt-psp-network-park-");
        try
        {
            using var error = new StringWriter(CultureInfo.InvariantCulture);
            var command = LevelMeshCommand.Create().Parse([path, stem, "--format", "glb", "-o", output.FullName]);
            Assert.Empty(command.Errors);
            var code = await command.InvokeAsync(new InvocationConfiguration
            {
                Output = TextWriter.Null, Error = error, EnableDefaultExceptionHandler = false
            }, token);
            Assert.True(code == 0, error.ToString());
            var file = Assert.Single(output.EnumerateFiles("*.glb"));
            Assert.Equal(stem + ".glb", file.Name, ignoreCase: true);
            var scene = ModelRoot.Load(file.FullName);
            Assert.Contains(scene.LogicalMeshes, m => m.Name.StartsWith("level__", StringComparison.Ordinal));
            Assert.Contains(scene.LogicalMeshes, m => m.Name.StartsWith("sky__", StringComparison.Ordinal));
        }
        finally
        {
            output.Delete(recursive: true);
        }
    }
}
