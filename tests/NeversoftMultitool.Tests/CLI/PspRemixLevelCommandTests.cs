// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using System.Globalization;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Core.Formats.Texture.Psp;

namespace NeversoftMultitool.Tests.CLI;

public sealed class PspRemixLevelCommandTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Underground 2 Remix (2005-2-15, PSP - Final)";
    private static readonly (string Name, string Stem)[] Menu =
    [
        ("TRAINING", "TR"), ("SANTA CRUZ", "SZ"), ("BOSTON", "BO"), ("ATLANTA", "AT"),
        ("BARCELONA", "BA"), ("BERLIN", "BE"), ("KYOTO", "JA"), ("AUSTRALIA", "AU"),
        ("NEW ORLEANS", "NO"), ("LAS VEGAS", "LV"), ("SKATOPIA", "ST"), ("PRO SKATER", "SE"),
        ("THE TRIANGLE", "SE2"), ("SCHOOL", "SC"), ("PHILADELPHIA", "PH"), ("DOWNHILL JAM", "DJ"),
        ("LOS ANGELES", "LA"), ("CANADA", "CA"), ("AIRPORT", "AP")
    ];

    [CorpusTheory]
    [InlineData("datap")]
    [InlineData("datap.wad")]
    public async Task ListsOrdinaryParksInRetailMenuOrder(string relative)
    {
        var command = Program.BuildRootCommand().Parse(["mesh", "level", Retail(relative)]);
        Assert.Empty(command.Errors);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var code = await command.InvokeAsync(new InvocationConfiguration
        {
            Output = output,
            Error = error,
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);
        Assert.True(code == 0, error.ToString());
        var rows = output.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(Menu.Length, rows.Length);
        for (var i = 0; i < Menu.Length; i++)
        {
            var columns = rows[i].Split('\t');
            Assert.Equal(3, columns.Length);
            Assert.Equal(Menu[i].Name, columns[0]);
            Assert.Equal(Menu[i].Stem, columns[1], ignoreCase: true);
            Assert.Equal(Menu[i].Stem + ".psp_level", columns[2], ignoreCase: true);
        }
    }

    [CorpusFact]
    public void TrainingUsesOriginalWadScenesAndItsLevelSelectSign()
    {
        var owner = ArchiveAssetBackend.TryOpen(Retail("datap.wad"));
        Assert.NotNull(owner);
        using var lease = owner.FileSystem;
        var token = TestContext.Current.CancellationToken;
        var training = Assert.Single(PspRemixParkCatalog.ReadArchive(owner, includeNetworkComponents: true, token),
            park => park.Name == "TRAINING");
        var main = Assert.IsType<ArchiveAssetSource>(PspRemixParkCatalog.ResolveMain(training, token));
        var sky = Assert.IsType<ArchiveAssetSource>(training.Sky);
        Assert.Same(owner, main.Backend);
        Assert.Same(owner, sky.Backend);
        Assert.Equal("levels/tr/tr.psp_level", main.Entry.FullName.Replace('\\', '/'), ignoreCase: true);
        Assert.Equal("levels/tr_sky/tr_sky.psp_level", sky.Entry.FullName.Replace('\\', '/'), ignoreCase: true);
        Assert.Equal(2, training.MainOccurrences.Count);
        Assert.Equal(2, training.SkyOccurrences.Count);
        Assert.Same(training.MainOccurrences[0], main.Entry);
        Assert.Same(training.SkyOccurrences[0], sky.Entry);

        var variants = PspRemixParkCatalog.WithNetworkVariants([training]).ToArray();
        var network = Assert.Single(variants, park => park.IsNetworkVariant);
        var networkMain = Assert.IsType<ArchiveAssetSource>(network.Main);
        Assert.Equal("levels/tr/tr_net.psp_level", networkMain.Entry.FullName.Replace('\\', '/'), ignoreCase: true);
        var rows = PspRemixParkCatalog.MapArchiveRows(owner, variants, token);
        Assert.Same(training, rows[main.Entry]);
        Assert.Same(network, rows[networkMain.Entry]);
        Assert.Equal(2, rows.Values.Count(park => park is not null));
        Assert.All(training.MainOccurrences.Skip(1).Concat(network.MainOccurrences.Skip(1))
            .Concat(training.SkyOccurrences), entry => Assert.Null(rows[entry]));

        var sign = training.Artwork;
        Assert.NotNull(sign);
        Assert.EndsWith("pre/levelselect.pre::images/levelselectsprites/sign_training.img.psp",
            sign.DisplayName.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
        var actual = PspRemixParkArtwork.Read(sign, 64, token);
        var original = PspImgFile.Parse(File.ReadAllBytes(Retail("datap/images/levelselectsprites/sign_training.img.psp")));
        Assert.True(original.Success, original.ErrorMessage);
        Assert.Equal((64, 64), (actual.Width, actual.Height));
        Assert.Equal(Assert.Single(original.Textures).Pixels, actual.Pixels.ToArray());
    }

    private string Retail(string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "The retail Remix PSP installation is unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), "PSP_GAME", "USRDIR", relative);
        Assert.SkipUnless(File.Exists(path) || Directory.Exists(path), $"The retail Remix input {relative} is unavailable.");
        return path;
    }
}
