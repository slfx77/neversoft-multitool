// SPDX-License-Identifier: 0BSD
using System.CommandLine;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Tests.Helpers;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace NeversoftMultitool.Tests.CLI;

public sealed class NdsImageCommandTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's American Sk8land (2005-10-1, DS - Final)", "Tony Hawk's American Sk8land (USA).nds",
        "vvobj/generated/gob/main.gob", "ca35f377.textureinfo.bin", "338dcafa", 8, 8, 0, 7, 0xff000000u)]
    [InlineData("Tony Hawk's Downhill Jam (2006-10-24, DS - Final)", "Tony Hawk's Downhill Jam (USA).nds",
        "vvobj/generated/gob/main.gob", "87c96670.textureinfo.bin", "80ac447f", 64, 32, 2, 29, 0xff635a10u)]
    [InlineData("Tony Hawk's Proving Ground (2007-8-13, DS - Final)", "Tony Hawk's Proving Ground (USA).nds",
        "gob/mainUS.gob", "b7df13e4.textureinfo.bin", "a61a0cf3", 64, 32, 0, 31, 0xffc6e7e7u)]
    public async Task ImageExportsOneOriginalCartridgeTextureBank(string build, string cartridgeName, string gobPath,
        string bankName, string pixelId, int width, int height, int x, int y, uint expectedPixel)
    {
        ArgumentNullException.ThrowIfNull(gobPath);
        const string prefix = "nmt-nds-image-";
        var token = TestContext.Current.CancellationToken;
        var cartridge = paths.FindSampleFile(build, cartridgeName);
        Assert.SkipWhen(cartridge is null, $"{build} cartridge sample not available.");

        var root = Directory.CreateTempSubdirectory(prefix);
        var output = Path.Combine(root.FullName, "output");
        try
        {
            var entryPath = gobPath.Replace('/', '\\').ToUpperInvariant() + "::" + bankName;
            var result = ImageCommand.Create().Parse([cartridge!, "--entry", entryPath, "-o", output]);
            Assert.Empty(result.Errors);
            Assert.Equal(0, await result.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                token));

            var png = Assert.Single(Directory.EnumerateFiles(output, "*.png", SearchOption.AllDirectories));
            var expectedName = Path.GetFileNameWithoutExtension(bankName) + "_000_" + pixelId + ".png";
            Assert.Equal(Path.Combine(output, cartridgeName, gobPath.Replace('/', Path.DirectorySeparatorChar),
                bankName + "_images", expectedName), png);
            using var image = await Image.LoadAsync<Rgba32>(png, token);
            Assert.Equal((width, height), (image.Width, image.Height));
            Assert.Equal(expectedPixel, image[x, y].PackedValue);
        }
        finally
        {
            TestDirectoryCleanup.Delete(root.FullName, Path.GetTempPath(), prefix);
        }
    }
}
